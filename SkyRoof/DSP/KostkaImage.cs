using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Deframing;
using VE3NEA.SkyTlm.Imaging;

namespace SkyRoof
{
  /// <summary>
  /// Reassembles the SSDV pictures KOSTKA (OK0KST) downlinks on its 9600 baud GFSK AX.25 channel.
  /// <para>The packets are standard SSDV with FEC, shortened to 196 bytes and carried as 200-byte
  /// frames with a short 0x55 preamble. Each packet carries the image ID, its own position, and a
  /// checksum, so a lost packet costs only its own block of the picture.</para>
  /// </summary>
  public sealed class KostkaImageAssembler : IImageAssembler
  {
    public const int NoradId = 69935;
    public const string Format = "kostka";

    public static bool Applies(int? norad) => norad == NoradId;

    readonly Dictionary<int, KostkaPacket> packets = new();
    KostkaImageHeader? header;

    public event Action<ImageProduct>? ImageUpdated;
    public event Action<ImageProduct>? ImageCompleted;

    public bool IsImageFrame(Frame frame) =>
      frame.CrcValid != false &&
      (KostkaSsdv.TrySlice(Payload(frame.Bytes), out _) || KostkaSsdv.TrySlice(frame.Bytes, out _));

    /// <summary>A parsed image packet's verdict for the frame list. Null when the frame is not one of
    /// these packets. A CRC failure that Reed-Solomon cannot repair is reported as a failed check.</summary>
    public static ImagePacketCheck? Check(Frame frame)
    {
      if (!KostkaSsdv.TrySlice(Payload(frame.Bytes), out var bytes) &&
          !KostkaSsdv.TrySlice(frame.Bytes, out bytes))
        return null;
      var packet = KostkaSsdv.ReadPacket(bytes);
      return packet == null
        ? new ImagePacketCheck(false, 0)
        : new ImagePacketCheck(true, packet.Corrections);
    }

    public void Push(Frame frame)
    {
      if (frame.CrcValid == false || !TryReadFrame(frame.Bytes, out var packet, out _)) return;

      if (header is { } current && current.ImageId != packet.Header.ImageId && packets.Count > 0)
      {
        ImageCompleted?.Invoke(Build());
        Clear();
      }

      if (packets.TryGetValue(packet.PacketId, out var have))
      {
        if (have.Corrections < packet.Corrections) return;
        if (have.Corrections == packet.Corrections && have.Data.AsSpan().SequenceEqual(packet.Data)) return;
        if (have.Corrections == packet.Corrections) return;
      }

      header = packet.Header;
      packets[packet.PacketId] = packet;
      ImageUpdated?.Invoke(Build());
    }

    public void Flush()
    {
      if (packets.Count == 0) return;
      ImageCompleted?.Invoke(Build());
      Clear();
    }

    void Clear()
    {
      packets.Clear();
      header = null;
    }

    ImageProduct Build() => Build(header!.Value.ImageId, header.Value.Callsign, packets);

    /// <summary>One picture from several receptions. The first reception wins a conflicting packet,
    /// and a reception whose header disagrees is left out.</summary>
    public static ImageProduct Combine(IReadOnlyList<IReadOnlyList<ImageFragment>> receptions, int imageId, string? source)
    {
      var packets = new Dictionary<int, KostkaPacket>();
      KostkaImageHeader? header = null;
      if (receptions.Count > 0) Place(packets, receptions[0], ref header, overwrite: true);
      for (int i = 1; i < receptions.Count; i++)
      {
        if (Disagrees(packets, receptions[i], header)) continue;
        Place(packets, receptions[i], ref header, overwrite: false);
      }
      return Build(imageId, source ?? header?.Callsign ?? "KOSTKA", packets);
    }

    static void Place(Dictionary<int, KostkaPacket> packets, IReadOnlyList<ImageFragment> fragments,
      ref KostkaImageHeader? header, bool overwrite)
    {
      foreach (var fragment in fragments)
      {
        var packet = KostkaSsdv.ReadPacket(fragment.Bytes);
        if (packet == null) continue;
        if (header is { } current && current.ImageId != packet.Header.ImageId) continue;
        header ??= packet.Header;
        if (!packets.ContainsKey(packet.PacketId) || overwrite)
          packets[packet.PacketId] = packet;
      }
    }

    static bool Disagrees(Dictionary<int, KostkaPacket> packets, IReadOnlyList<ImageFragment> fragments,
      KostkaImageHeader? header)
    {
      foreach (var fragment in fragments)
      {
        var packet = KostkaSsdv.ReadPacket(fragment.Bytes);
        if (packet == null) continue;
        if (header is { } current && current.ImageId != packet.Header.ImageId) return true;
        if (packets.TryGetValue(packet.PacketId, out var have) &&
            !have.Data.AsSpan().SequenceEqual(packet.Data))
          return true;
      }
      return false;
    }

    static ImageProduct Build(int imageId, string source, Dictionary<int, KostkaPacket> packets)
    {
      var ordered = packets.Values.OrderBy(p => p.PacketId).ToList();
      var fragments = ordered
        .Select(p => new ImageFragment(p.PacketId, p.Data, p.Corrections))
        .ToList();

      int? end = ordered.Where(p => p.EndOfImage).Select(p => (int?)p.PacketId).Max();
      int expected = end is int last ? last + 1 : (ordered.Count == 0 ? 0 : ordered[^1].PacketId + 1);
      var scan = KostkaSsdv.Reconstruct(ordered);
      bool complete = end is int eoi && packets.Count == eoi + 1 && scan.Finished;
      var header = ordered.Count > 0 ? ordered[0].Header : default;

      return new ImageProduct(
        imageId,
        string.IsNullOrEmpty(source) ? "KOSTKA" : source,
        scan.Jpeg,
        header.Width,
        header.Height,
        fragments.Count,
        expected,
        -1,
        complete,
        fragments,
        Format,
        null,
        null);
    }

    internal static bool TryReadFrame(byte[] frame, out KostkaPacket packet, out byte[] bytes)
    {
      packet = null!;
      bytes = [];
      if (!KostkaSsdv.TrySlice(Payload(frame), out bytes) && !KostkaSsdv.TrySlice(frame, out bytes))
        return false;
      var parsed = KostkaSsdv.ReadPacket(bytes);
      if (parsed == null) return false;
      packet = parsed;
      return true;
    }

    static byte[] Payload(byte[] frame)
    {
      int addr = Ax25Address.AddressFieldLength(frame);
      if (addr >= 14 && frame.Length > addr + 2 && frame[addr] == 0x03)
        return frame[(addr + 2)..];
      return frame;
    }
  }
}
