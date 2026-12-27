using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Deframing;
using VE3NEA.SkyTlm.Imaging;

namespace SkyRoof
{
  /// <summary>
  /// Reassembles the pictures Marina (OM9MAR) downlinks as AX.25 UI frames.
  /// <para>Each frame's info field is <c>IMG,datetime,uid,packet,total,base64</c>. The chunks are
  /// slices of one JPEG or PNG, 128 bytes by default. Missing packets are zero-filled so later
  /// packets stay at their file offsets, then a partial file is recovered far enough to preview.</para>
  /// </summary>
  public sealed class MarinaImageAssembler : IImageAssembler
  {
    public const int NoradId = 69920;
    public const string Format = "marina";
    public const int DefaultChunkSize = 128;

    static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    static readonly byte[] JpegSoi = [0xFF, 0xD8, 0xFF];
    static readonly byte[] JpegEoi = [0xFF, 0xD9];
    static readonly byte[] PngIend = [0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];

    static readonly Regex PacketRe = new(
      @"IMG,(?<datetime>\d+),(?<uid>[0-9A-Fa-f]+),(?<pkt>\d+),(?<total>\d+),(?<b64>[A-Za-z0-9+/]+={0,2})",
      RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool Applies(int? norad) => norad == NoradId;

    readonly Dictionary<int, byte[]> chunks = new();
    string? uid;
    int imageId;
    int total;

    public event Action<ImageProduct>? ImageUpdated;
    public event Action<ImageProduct>? ImageCompleted;

    public bool IsImageFrame(Frame frame) =>
      frame.CrcValid != false && TryParseFrame(frame.Bytes, out _);

    public static ImagePacketCheck? Check(Frame frame)
    {
      if (!TryParseFrame(frame.Bytes, out _)) return null;
      return new ImagePacketCheck(frame.CrcValid != false, 0);
    }

    public void Push(Frame frame)
    {
      if (frame.CrcValid == false || !TryParseFrame(frame.Bytes, out var packet)) return;

      bool other = uid != null && (uid != packet.Uid || total != packet.Total);
      if (other && chunks.Count > 0)
      {
        ImageCompleted?.Invoke(Build());
        Clear();
      }

      if (chunks.TryGetValue(packet.Packet, out var have))
      {
        if (have.AsSpan().SequenceEqual(packet.Data)) return;
        return;
      }

      uid = packet.Uid;
      imageId = packet.ImageId;
      total = packet.Total;
      chunks[packet.Packet] = packet.Data;

      var product = Build();
      ImageUpdated?.Invoke(product);
    }

    public void Flush()
    {
      if (chunks.Count == 0) return;
      ImageCompleted?.Invoke(Build());
      Clear();
    }

    void Clear()
    {
      chunks.Clear();
      uid = null;
      imageId = 0;
      total = 0;
    }

    ImageProduct Build() => Build(imageId, uid ?? "Marina", total, chunks);

    /// <summary>One picture from several receptions. The first reception wins a conflicting packet,
    /// and a reception whose packet total disagrees is left out.</summary>
    public static ImageProduct Combine(IReadOnlyList<IReadOnlyList<ImageFragment>> receptions, int imageId, string? source)
    {
      var chunks = new Dictionary<int, byte[]>();
      int total = 0;
      if (receptions.Count > 0) Place(chunks, receptions[0], ref total, overwrite: true);
      for (int i = 1; i < receptions.Count; i++)
      {
        if (Disagrees(chunks, receptions[i], total)) continue;
        Place(chunks, receptions[i], ref total, overwrite: false);
      }
      return Build(imageId, source ?? "Marina", total, chunks);
    }

    static void Place(Dictionary<int, byte[]> chunks, IReadOnlyList<ImageFragment> fragments, ref int total, bool overwrite)
    {
      foreach (var fragment in fragments)
      {
        if (!TryReadFragment(fragment, out int packetTotal, out var data)) continue;
        if (total == 0) total = packetTotal;
        if (packetTotal != total) continue;
        if (!chunks.ContainsKey(fragment.Id) || overwrite) chunks[fragment.Id] = data;
      }
    }

    static bool Disagrees(Dictionary<int, byte[]> chunks, IReadOnlyList<ImageFragment> fragments, int total)
    {
      foreach (var fragment in fragments)
      {
        if (!TryReadFragment(fragment, out int packetTotal, out var data)) continue;
        if (total != 0 && packetTotal != total) return true;
        if (chunks.TryGetValue(fragment.Id, out var have) && !have.AsSpan().SequenceEqual(data)) return true;
      }
      return false;
    }

    static ImageProduct Build(int imageId, string source, int total, Dictionary<int, byte[]> chunks)
    {
      var fragments = new List<ImageFragment>();
      foreach (var pair in chunks.OrderBy(p => p.Key))
        fragments.Add(new ImageFragment(pair.Key, WriteFragment(total, pair.Value), 0));

      int expected = Math.Max(total, fragments.Count);
      int received = fragments.Count;
      byte[] file = Reconstruct(total, chunks);
      string? format = DetectFormat(file);
      bool complete = total > 0 && received == total && format != null;

      if (complete) file = TrimImage(file, format);
      else if (format != null) file = Recover(file, format!);
      else if (received == 0 || DetectFormat(chunks.GetValueOrDefault(1) ?? []) == null)
        file = [];

      TryReadSize(file, out int width, out int height);
      int firstGap = FirstGapOffset(total, chunks);

      return new ImageProduct(
        imageId,
        source,
        file,
        width,
        height,
        received,
        expected,
        firstGap,
        complete,
        fragments,
        Format,
        null,
        null);
    }

    static byte[] Reconstruct(int total, Dictionary<int, byte[]> chunks)
    {
      if (total <= 0 || chunks.Count == 0) return [];
      int chunkSize = InferChunkSize(total, chunks);
      using var stream = new MemoryStream();
      for (int i = 1; i <= total; i++)
      {
        if (chunks.TryGetValue(i, out var data)) stream.Write(data);
        else if (i != total) stream.Write(new byte[chunkSize]);
      }
      return stream.ToArray();
    }

    static int InferChunkSize(int total, Dictionary<int, byte[]> chunks)
    {
      foreach (var pair in chunks)
        if (pair.Key != total) return pair.Value.Length;
      return chunks.Count < total ? DefaultChunkSize : chunks.Values.First().Length;
    }

    static int FirstGapOffset(int total, Dictionary<int, byte[]> chunks)
    {
      if (total <= 0) return -1;
      int chunkSize = InferChunkSize(total, chunks);
      for (int i = 1; i <= total; i++)
        if (!chunks.ContainsKey(i)) return (i - 1) * chunkSize;
      return -1;
    }

    public static bool TryParseFrame(byte[] frame, out MarinaPacket packet)
    {
      if (TryParsePayload(frame, out packet)) return true;

      int addr = Ax25Address.AddressFieldLength(frame);
      if (addr >= 14 && frame.Length > addr + 2 && frame[addr] == 0x03 && frame[addr + 1] == 0xF0)
        return TryParsePayload(frame[(addr + 2)..], out packet);

      packet = default;
      return false;
    }

    static bool TryParsePayload(byte[] payload, out MarinaPacket packet)
    {
      packet = default;
      int end = payload.Length;
      while (end > 0 && payload[end - 1] == 0) end--;
      if (end == 0) return false;

      string text = Encoding.ASCII.GetString(payload, 0, end);
      var match = PacketRe.Match(text);
      if (!match.Success) return false;

      if (!int.TryParse(match.Groups["pkt"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int pkt))
        return false;
      if (!int.TryParse(match.Groups["total"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int total))
        return false;
      if (total < 1 || total > 4096 || pkt < 1 || pkt > total) return false;

      string uid = match.Groups["uid"].Value.ToUpperInvariant();
      if (!TryImageId(uid, out int imageId)) return false;
      if (!TryDecodeChunk(match.Groups["b64"].Value, out var data) || data.Length == 0) return false;

      packet = new MarinaPacket(uid, imageId, pkt, total, data);
      return true;
    }

    static bool TryImageId(string uid, out int imageId)
    {
      imageId = 0;
      bool hex = uid.Any(c => c is >= 'A' and <= 'F');
      if (hex) return int.TryParse(uid, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out imageId);
      return int.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out imageId);
    }

    // A short last chunk can be followed by leftovers of the previous frame. The real data comes
    // first, so a damaged length is repaired the same way the published reconstruction tool does.
    static bool TryDecodeChunk(string b64, out byte[] data)
    {
      data = [];
      string raw = b64.TrimEnd('=');
      if (raw.Length % 4 == 1) raw = raw[..^1];
      try
      {
        data = Convert.FromBase64String(raw + new string('=', (4 - raw.Length % 4) % 4));
        return true;
      }
      catch (FormatException)
      {
        return false;
      }
    }

    static byte[] WriteFragment(int total, byte[] data)
    {
      var bytes = new byte[2 + data.Length];
      bytes[0] = (byte)(total >> 8);
      bytes[1] = (byte)total;
      data.CopyTo(bytes, 2);
      return bytes;
    }

    static bool TryReadFragment(ImageFragment fragment, out int total, out byte[] data)
    {
      total = 0;
      data = [];
      if (fragment.Id < 1 || fragment.Bytes.Length < 3) return false;
      total = (fragment.Bytes[0] << 8) | fragment.Bytes[1];
      if (total < fragment.Id || total > 4096) return false;
      data = fragment.Bytes[2..];
      return data.Length > 0;
    }

    public static string? DetectFormat(byte[] data)
    {
      if (data.AsSpan().StartsWith(PngSignature)) return "png";
      if (data.AsSpan().StartsWith(JpegSoi)) return "jpeg";
      return null;
    }

    static byte[] TrimImage(byte[] data, string? format)
    {
      if (format == "png")
      {
        int pos = PngSignature.Length;
        while (pos + 12 <= data.Length)
        {
          int length = ReadInt32(data, pos);
          var type = data.AsSpan(pos + 4, 4);
          pos += 12 + length;
          if (type.SequenceEqual("IEND"u8)) return data[..pos];
        }
      }
      else if (format == "jpeg")
      {
        int eoi = LastIndexOf(data, JpegEoi);
        if (eoi >= 0) return data[..(eoi + 2)];
      }
      return data;
    }

    static byte[] Recover(byte[] data, string format) =>
      format == "png" ? RecoverPng(data) : RecoverJpeg(data);

    static byte[] RecoverJpeg(byte[] data)
    {
      int eoi = LastIndexOf(data, JpegEoi);
      if (eoi >= 0) return data[..(eoi + 2)];
      var recovered = new byte[data.Length + 2];
      data.CopyTo(recovered, 0);
      recovered[^2] = 0xFF;
      recovered[^1] = 0xD9;
      return recovered;
    }

    static byte[] RecoverPng(byte[] data)
    {
      if (!data.AsSpan().StartsWith(PngSignature)) return data;
      int pos = PngSignature.Length;
      while (pos + 12 <= data.Length)
      {
        int length = ReadInt32(data, pos);
        int end = pos + 12 + length;
        if (end > data.Length) break;
        uint crc = (uint)ReadInt32(data, end - 4);
        if (Crc32(data.AsSpan(pos + 4, 4 + length)) != crc) break;
        bool iend = data.AsSpan(pos + 4, 4).SequenceEqual("IEND"u8);
        pos = end;
        if (iend) return data[..pos];
      }

      var recovered = new byte[pos + PngIend.Length];
      data.AsSpan(0, pos).CopyTo(recovered);
      PngIend.CopyTo(recovered, pos);
      return recovered;
    }

    static bool TryReadSize(byte[] data, out int width, out int height)
    {
      width = 0;
      height = 0;
      if (data.AsSpan().StartsWith(PngSignature) && data.Length >= 24)
      {
        width = ReadInt32(data, 16);
        height = ReadInt32(data, 20);
        return width > 0 && height > 0;
      }

      if (!data.AsSpan().StartsWith(JpegSoi)) return false;
      int i = 2;
      while (i + 8 < data.Length)
      {
        if (data[i] != 0xFF) { i++; continue; }
        byte marker = data[i + 1];
        if (marker is 0xC0 or 0xC1 or 0xC2)
        {
          height = (data[i + 5] << 8) | data[i + 6];
          width = (data[i + 7] << 8) | data[i + 8];
          return width > 0 && height > 0;
        }
        if (marker is 0xD8 or 0xD9 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
        int length = (data[i + 2] << 8) | data[i + 3];
        if (length < 2) break;
        i += 2 + length;
      }
      return false;
    }

    static int ReadInt32(byte[] data, int offset) =>
      (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    static int LastIndexOf(byte[] data, byte[] pattern)
    {
      for (int i = data.Length - pattern.Length; i >= 0; i--)
        if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
      return -1;
    }

    static uint Crc32(ReadOnlySpan<byte> data)
    {
      uint crc = 0xFFFFFFFF;
      foreach (byte b in data)
      {
        crc ^= b;
        for (int i = 0; i < 8; i++)
          crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
      }
      return crc ^ 0xFFFFFFFF;
    }
  }

  public readonly record struct MarinaPacket(string Uid, int ImageId, int Packet, int Total, byte[] Data);
}
