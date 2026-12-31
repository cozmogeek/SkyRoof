namespace SkyRoof
{
  /// <summary>
  /// KOSTKA SSDV: Philip Heron packets shortened to 196 bytes, with the usual CRC-32 and
  /// Reed-Solomon parity. The JPEG scan is rebuilt from the MCU stream the packets carry.
  /// </summary>
  static class KostkaSsdv
  {
    public const byte Sync = 0x55;
    public const byte Normal = 0x66;
    public const byte NoFec = 0x67;
    public const int PacketSize = 196;
    public const int FrameSize = 200;
    const int HeaderSize = 15;
    const int CrcSize = 4;
    const int ParitySize = 32;
    const int MinPacketSize = HeaderSize + CrcSize + ParitySize + 1;
    const int MaxPacketSize = 256;
    const string CallsignAlphabet = "-0123456789---ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    public static bool LooksLikePacket(ReadOnlySpan<byte> data) =>
      TrySlice(data, out _);

    public static bool TrySlice(ReadOnlySpan<byte> data, out byte[] packet)
    {
      packet = [];
      int start = IndexOfSync(data);
      if (start < 0) return false;
      data = data[start..];
      while (data.Length > PacketSize && data[0] == Sync && data[1] == Sync)
        data = data[1..];
      if (data.Length < PacketSize) return false;
      if (data[0] != Sync || data[1] is not (Normal or NoFec)) return false;
      packet = data[..PacketSize].ToArray();
      return true;
    }

    static int IndexOfSync(ReadOnlySpan<byte> data)
    {
      for (int i = 0; i + 1 < data.Length; i++)
        if (data[i] == Sync && data[i + 1] is Normal or NoFec)
          return i;
      return -1;
    }

    public static KostkaPacket? ReadPacket(byte[] data)
    {
      if (data.Length < MinPacketSize || data.Length > MaxPacketSize) return null;
      data = (byte[])data.Clone();
      data[0] = Sync;

      int normalPayloadEnd = data.Length - CrcSize - ParitySize;
      int corrections = 0;
      byte packetType = data[1];
      int payloadEnd = packetType == NoFec ? data.Length - CrcSize : normalPayloadEnd;
      if (packetType is not (Normal or NoFec) || !ValidCrc(data, payloadEnd))
      {
        var coded = new byte[data.Length - 1];
        coded[0] = Normal;
        data.AsSpan(2).CopyTo(coded.AsSpan(1));
        var corrected = KostkaFec.Correct(coded);
        if (corrected == null) return null;
        data = new byte[corrected.Value.Data.Length + 1];
        data[0] = Sync;
        corrected.Value.Data.CopyTo(data, 1);
        corrections = corrected.Value.Corrections;
        if (data[1] != Normal || !ValidCrc(data, normalPayloadEnd)) return null;
        packetType = Normal;
      }

      byte flags = data[11];
      var header = new KostkaImageHeader(
        CallsignCode: ReadUInt32(data, 2),
        ImageId: data[6],
        Width: data[9] * 16,
        Height: data[10] * 16,
        Quality: ((flags >> 3) & 7) ^ 4,
        McuMode: flags & 3,
        PacketType: packetType,
        PacketSize: data.Length);
      if (header.McuCount is <= 0 or > 0xFFFF) return null;

      int mcuId = (data[13] << 8) | data[14];
      int payloadLength = header.PayloadEnd - HeaderSize;
      if (mcuId != 0xFFFF && (mcuId >= header.McuCount || data[12] >= payloadLength))
        return null;

      return new KostkaPacket(
        Data: data,
        Header: header,
        PacketId: (data[7] << 8) | data[8],
        McuId: mcuId == 0xFFFF ? null : mcuId,
        McuOffset: data[12],
        EndOfImage: (flags & 4) != 0,
        Corrections: corrections);
    }

    static bool ValidCrc(byte[] data, int end) =>
      Crc32(data.AsSpan(1, end - 1)) == ReadUInt32(data, end);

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

    static uint ReadUInt32(byte[] data, int offset) =>
      ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) |
      ((uint)data[offset + 2] << 8) | data[offset + 3];

    public static string Callsign(uint code)
    {
      if (code >= 40u * 40 * 40 * 40 * 40 * 40) return "";
      var chars = new List<char>();
      while (code > 0)
      {
        chars.Add(CallsignAlphabet[(int)(code % 40)]);
        code /= 40;
      }
      return new string(chars.ToArray());
    }

    public static KostkaJpegScan Reconstruct(IReadOnlyList<KostkaPacket> packets)
    {
      if (packets.Count == 0) return new KostkaJpegScan([], false, 0);
      try
      {
        var decoder = new KostkaJpegDecoder(packets[0].Header);
        foreach (var packet in packets) decoder.Add(packet);
        return decoder.Snapshot();
      }
      catch (InvalidOperationException)
      {
        return new KostkaJpegScan([], false, 0);
      }
    }
  }

  readonly record struct KostkaImageHeader(
    uint CallsignCode, int ImageId, int Width, int Height, int Quality, int McuMode, byte PacketType, int PacketSize)
  {
    public int McuCount => (Width / 16) * (Height / 16) * (McuMode switch { 0 => 1, 1 => 2, 2 => 2, _ => 4 });
    public int PayloadEnd => PacketSize - 4 - (PacketType == KostkaSsdv.Normal ? 32 : 0);
    public string Callsign => KostkaSsdv.Callsign(CallsignCode);
  }

  sealed record KostkaPacket(
    byte[] Data, KostkaImageHeader Header, int PacketId, int? McuId, int McuOffset, bool EndOfImage, int Corrections)
  {
    public ReadOnlySpan<byte> Payload => Data.AsSpan(15, Header.PayloadEnd - 15);
  }

  readonly record struct KostkaJpegScan(byte[] Jpeg, bool Finished, int DecodedMcus);

  static class KostkaFec
  {
    const int FieldOrder = 255;
    const int Polynomial = 0x187;
    const int Parity = 32;
    const int FirstRoot = 112;
    const int RootStep = 11;

    static readonly byte[] Powers = new byte[FieldOrder];
    static readonly byte[] Logs = new byte[256];
    static readonly byte[] Roots = new byte[Parity];

    static KostkaFec()
    {
      int symbol = 1;
      for (int exponent = 0; exponent < FieldOrder; exponent++)
      {
        Powers[exponent] = (byte)symbol;
        Logs[symbol] = (byte)exponent;
        symbol <<= 1;
        if ((symbol & 0x100) != 0) symbol ^= Polynomial;
      }
      for (int i = 0; i < Parity; i++)
        Roots[i] = Power((FirstRoot + i) * RootStep);
    }

    public static (byte[] Data, int Corrections)? Correct(byte[] data)
    {
      var syndromes = new int[Parity];
      bool clean = true;
      for (int i = 0; i < Parity; i++)
      {
        syndromes[i] = Evaluate(data, Roots[i]);
        if (syndromes[i] != 0) clean = false;
      }
      if (clean) return (data, 0);

      var locator = ErrorLocator(syndromes);
      Array.Reverse(locator);
      int degree = locator.Length - 1;
      if (degree <= 0 || degree > Parity / 2) return null;

      var powers = new List<int>();
      for (int power = 0; power < data.Length; power++)
        if (Evaluate(locator, Power(-RootStep * power)) == 0)
          powers.Add(power);
      if (powers.Count != degree) return null;

      var values = ErrorValues(powers, syndromes);
      if (values == null) return null;

      var repaired = (byte[])data.Clone();
      for (int i = 0; i < powers.Count; i++)
        repaired[repaired.Length - 1 - powers[i]] ^= (byte)values[i];
      for (int i = 0; i < Parity; i++)
        if (Evaluate(repaired, Roots[i]) != 0) return null;
      return (repaired, degree);
    }

    static int[] ErrorLocator(int[] syndromes)
    {
      var locator = new int[Parity + 1];
      locator[0] = 1;
      var previous = (int[])locator.Clone();
      int degree = 0, shift = 1, lastDiscrepancy = 1;
      for (int index = 0; index < syndromes.Length; index++)
      {
        int discrepancy = syndromes[index];
        for (int offset = 1; offset <= degree; offset++)
          discrepancy ^= Multiply(locator[offset], syndromes[index - offset]);
        if (discrepancy == 0)
        {
          shift++;
          continue;
        }

        var old = (int[])locator.Clone();
        int scale = Power(Logs[discrepancy] - Logs[lastDiscrepancy]);
        for (int offset = 0; offset < Parity + 1 - shift; offset++)
          locator[offset + shift] ^= Multiply(scale, previous[offset]);
        if (2 * degree <= index)
        {
          degree = index + 1 - degree;
          previous = old;
          lastDiscrepancy = discrepancy;
          shift = 1;
        }
        else shift++;
      }
      var trimmed = new int[degree + 1];
      Array.Copy(locator, trimmed, trimmed.Length);
      return trimmed;
    }

    static int[]? ErrorValues(List<int> powers, int[] syndromes)
    {
      int size = powers.Count;
      var rows = new int[size][];
      for (int index = 0; index < size; index++)
      {
        rows[index] = new int[size + 1];
        for (int column = 0; column < size; column++)
          rows[index][column] = Power((FirstRoot + index) * RootStep * powers[column]);
        rows[index][size] = syndromes[index];
      }

      for (int column = 0; column < size; column++)
      {
        int pivot = -1;
        for (int index = column; index < size; index++)
          if (rows[index][column] != 0) { pivot = index; break; }
        if (pivot < 0) return null;
        (rows[column], rows[pivot]) = (rows[pivot], rows[column]);
        var row = rows[column];
        int inverse = Power(-Logs[row[column]]);
        for (int i = 0; i < row.Length; i++) row[i] = Multiply(row[i], inverse);
        for (int index = 0; index < size; index++)
        {
          if (index == column || rows[index][column] == 0) continue;
          int scale = rows[index][column];
          for (int offset = column; offset < row.Length; offset++)
            rows[index][offset] ^= Multiply(scale, row[offset]);
        }
      }

      var values = new int[size];
      for (int i = 0; i < size; i++) values[i] = rows[i][size];
      return values;
    }

    static byte Power(int exponent) => Powers[Mod(exponent)];

    static int Mod(int exponent)
    {
      int r = exponent % FieldOrder;
      return r < 0 ? r + FieldOrder : r;
    }

    static int Multiply(int left, int right) =>
      left == 0 || right == 0 ? 0 : Power(Logs[left] + Logs[right]);

    static int Evaluate(IReadOnlyList<int> coefficients, int point)
    {
      int value = 0;
      for (int i = 0; i < coefficients.Count; i++)
        value = Multiply(value, point) ^ coefficients[i];
      return value;
    }

    static int Evaluate(byte[] data, int point)
    {
      int value = 0;
      foreach (byte b in data) value = Multiply(value, point) ^ b;
      return value;
    }
  }

  sealed class KostkaJpegDecoder
  {
    readonly KostkaImageHeader header;
    readonly KostkaScan scan;
    int expected;

    public KostkaJpegDecoder(KostkaImageHeader header)
    {
      this.header = header;
      scan = new KostkaScan(header);
    }

    public void Add(KostkaPacket packet)
    {
      if (!packet.Header.Equals(header))
        throw new InvalidOperationException("The SSDV packets belong to different images.");
      if (packet.PacketId < expected || scan.Mcu == scan.McuCount) return;

      var payload = packet.Payload;
      if (packet.McuId is int mcuId)
      {
        if (packet.PacketId == expected) scan.Feed(payload[..packet.McuOffset], mcuId);
        else scan.FillGap(mcuId);
        if (!scan.Restart(mcuId)) return;
        payload = payload[packet.McuOffset..];
      }
      else if (packet.PacketId != expected) return;

      scan.Feed(payload, scan.McuCount);
      expected = packet.PacketId + 1;
    }

    public KostkaJpegScan Snapshot()
    {
      var copy = scan.Clone();
      bool finished = copy.Mcu == copy.McuCount;
      copy.FillGap(copy.McuCount);
      return new KostkaJpegScan(copy.Finish(), finished, copy.DecodedMcus);
    }
  }

  sealed class KostkaScan
  {
    static readonly byte[] LumaQuantization = Convert.FromHexString(
      "100c0c0e0c0a100e0e0e1212101418281a181616183224261e283a343e3c3a34383840485c4e404458463838506e525860626868683e4e727a7064785c666864");
    static readonly byte[] ChromaQuantization = Convert.FromHexString("121212161616301a1a3064423842").Concat(Enumerable.Repeat((byte)0x64, 50)).ToArray();
    static readonly int[] QuantizationScale = [5000, 357, 172, 116, 100, 58, 28, 0];
    static readonly byte[] LumaSampling = [0x22, 0x12, 0x21, 0x11];
    static readonly int[] LumaBlocks = [4, 2, 2, 1];
    static readonly KostkaHuffman[] Codes = BuildCodes();

    readonly KostkaJpegWriter writer;
    readonly int[] components;
    readonly int[] dc = [0, 0, 0];
    int block;
    int coefficient;
    int absoluteMcu;
    int bits;
    int available;
    int? symbol;

    public int Mcu { get; private set; }
    public int McuCount { get; }
    public int DecodedMcus { get; private set; }

    public KostkaScan(KostkaImageHeader header)
    {
      writer = new KostkaJpegWriter(header);
      McuCount = header.McuCount;
      components = Enumerable.Repeat(0, LumaBlocks[header.McuMode]).Concat([1, 2]).ToArray();
    }

    KostkaScan(KostkaScan other)
    {
      writer = other.writer.Clone();
      components = other.components;
      Array.Copy(other.dc, dc, dc.Length);
      block = other.block;
      coefficient = other.coefficient;
      absoluteMcu = other.absoluteMcu;
      bits = other.bits;
      available = other.available;
      symbol = other.symbol;
      Mcu = other.Mcu;
      McuCount = other.McuCount;
      DecodedMcus = other.DecodedMcus;
    }

    public KostkaScan Clone() => new(this);

    public byte[] Finish() => writer.Finish();

    public void Feed(ReadOnlySpan<byte> data, int limit)
    {
      int start = Mcu;
      foreach (byte value in data)
      {
        if (Mcu >= limit) break;
        bits = (bits << 8) | value;
        available += 8;
        while (Mcu < limit && Coefficient()) { }
      }
      DecodedMcus += Mcu - start;
    }

    public bool Restart(int mcu)
    {
      if (Mcu != mcu || block != 0 || coefficient != 0) return false;
      ResetBits();
      absoluteMcu = mcu;
      return true;
    }

    public void FillGap(int nextMcu)
    {
      if (Mcu >= nextMcu) return;
      if (coefficient != 0)
      {
        writer.Symbol(Table(components[block], ac: true), 0);
        block++;
      }
      if (block != 0)
      {
        for (int i = block; i < components.Length; i++)
        {
          writer.Dc(components[i], 0);
          writer.Symbol(Table(components[i], ac: true), 0);
        }
        block = 0;
        Mcu++;
      }
      writer.BlankMcus(components, nextMcu - Mcu);
      Mcu = nextMcu;
      coefficient = 0;
      ResetBits();
    }

    bool Coefficient()
    {
      int component = components[block];
      bool ac = coefficient > 0;
      var table = Table(component, ac);
      if (symbol == null)
      {
        var match = table.Match(bits, available);
        if (match == null) return false;
        symbol = match.Value.Symbol;
        Take(match.Value.Width);
      }

      int valueSymbol = symbol.Value;
      int width = valueSymbol & 0x0F;
      if (available < width) return false;
      int extra = Take(width);
      symbol = null;

      if (!ac)
      {
        int value = extra;
        if (width != 0 && extra < 1 << (width - 1)) value -= (1 << width) - 1;
        if (Mcu == absoluteMcu && (block == 0 || component != 0))
        {
          writer.Dc(component, value - dc[component]);
          dc[component] = value;
        }
        else
        {
          writer.Symbol(table, valueSymbol, extra);
          dc[component] += value;
        }
        coefficient = 1;
        return true;
      }

      writer.Symbol(table, valueSymbol, extra);
      coefficient = valueSymbol == 0 ? 64 : coefficient + (valueSymbol >> 4) + 1;
      if (coefficient > 64) throw new InvalidOperationException("Too many coefficients in a JPEG block.");
      if (coefficient == 64)
      {
        coefficient = 0;
        block++;
        if (block == components.Length)
        {
          block = 0;
          Mcu++;
        }
      }
      return true;
    }

    int Take(int width)
    {
      available -= width;
      int value = bits >> available;
      bits &= (1 << available) - 1;
      return value;
    }

    void ResetBits()
    {
      bits = 0;
      available = 0;
      symbol = null;
    }

    static KostkaHuffman Table(int component, bool ac) => Codes[2 * (component != 0 ? 1 : 0) + (ac ? 1 : 0)];

    static KostkaHuffman[] BuildCodes()
    {
      byte[] lumaDc = Convert.FromHexString("0000010501010101010100000000000000").Concat(Enumerable.Range(0, 12).Select(i => (byte)i)).ToArray();
      byte[] chromaDc = Convert.FromHexString("0100030101010101010101010000000000").Concat(Enumerable.Range(0, 12).Select(i => (byte)i)).ToArray();
      byte[] lumaAc = Convert.FromHexString(
        "100002010303020403050504040000017d01020300041105122131410613516107227114328191a1082342b1c11552d1f02433627282090a161718191a25262728292a3435363738393a434445464748494a535455565758595a636465666768696a737475767778797a838485868788898a92939495969798999aa2a3a4a5a6a7a8a9aab2b3b4b5b6b7b8b9bac2c3c4c5c6c7c8c9cad2d3d4d5d6d7d8d9dae1e2e3e4e5e6e7e8e9eaf1f2f3f4f5f6f7f8f9fa");
      byte[] chromaAc = Convert.FromHexString(
        "1100020102040403040705040400010277000102031104052131061241510761711322328108144291a1b1c109233352f0156272d10a162434e125f11718191a262728292a35363738393a434445464748494a535455565758595a636465666768696a737475767778797a82838485868788898a92939495969798999aa2a3a4a5a6a7a8a9aab2b3b4b5b6b7b8b9bac2c3c4c5c6c7c8c9cad2d3d4d5d6d7d8d9dae2e3e4e5e6e7e8e9eaf2f3f4f5f6f7f8f9fa");
      return [new(lumaDc), new(lumaAc), new(chromaDc), new(chromaAc)];
    }

    sealed class KostkaJpegWriter
    {
      readonly List<byte> data;
      int bits;
      int count;

      public KostkaJpegWriter(KostkaImageHeader header) => data = [.. JpegHeader(header)];

      KostkaJpegWriter(KostkaJpegWriter other)
      {
        data = [.. other.data];
        bits = other.bits;
        count = other.count;
      }

      public KostkaJpegWriter Clone() => new(this);

      public void Symbol(KostkaHuffman table, int symbol, int extra = 0)
      {
        if (!table.Encode.TryGetValue(symbol, out var code))
          throw new InvalidOperationException("Coefficient is outside the baseline JPEG range.");
        Write(code.Code, code.Width);
        Write(extra, symbol & 0x0F);
      }

      public void Dc(int component, int value)
      {
        int width = value == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(value));
        int bitsValue = value >= 0 ? value : value + (1 << width) - 1;
        Symbol(Table(component, ac: false), width, bitsValue);
      }

      public void BlankMcus(int[] components, int count)
      {
        int packed = 0, width = 0;
        foreach (int component in components)
        {
          foreach (bool ac in new[] { false, true })
          {
            var code = Table(component, ac).Encode[0];
            packed = (packed << code.Width) | code.Code;
            width += code.Width;
          }
        }

        int groups = count / 8, remainder = count % 8;
        if (groups > 1)
        {
          for (int i = 0; i < 8; i++) Write(packed, width);
          int start = data.Count;
          for (int i = 0; i < 8; i++) Write(packed, width);
          var block = data.Skip(start).ToArray();
          for (int i = 0; i < groups - 2; i++) data.AddRange(block);
        }
        else remainder = count;
        for (int i = 0; i < remainder; i++) Write(packed, width);
      }

      public byte[] Finish()
      {
        if (count != 0) Write((1 << (8 - count)) - 1, 8 - count);
        data.Add(0xFF);
        data.Add(0xD9);
        return data.ToArray();
      }

      void Write(int value, int width)
      {
        if (width == 0) return;
        bits = (bits << width) | value;
        count += width;
        while (count >= 8)
        {
          count -= 8;
          int next = bits >> count;
          bits &= (1 << count) - 1;
          data.Add((byte)next);
          if (next == 0xFF) data.Add(0);
        }
      }

      static byte[] JpegHeader(KostkaImageHeader header)
      {
        int scale = QuantizationScale[header.Quality];
        var parts = new List<byte> { 0xFF, 0xD8 };
        parts.AddRange(Marker(0xE0, "JFIF\0\x01\x01\x01\0H\0H\0\0"u8.ToArray()));
        foreach (var (index, values) in new[] { (0, LumaQuantization), (1, ChromaQuantization) })
        {
          var quantized = values.Select(v => (byte)Math.Clamp((v * scale + 50) / 100, 1, 255)).ToArray();
          parts.AddRange(Marker(0xDB, [(byte)index, .. quantized]));
        }
        parts.AddRange(Marker(0xC0,
        [
          8, (byte)(header.Height >> 8), (byte)header.Height, (byte)(header.Width >> 8), (byte)header.Width,
          3, 1, LumaSampling[header.McuMode], 0, 2, 0x11, 1, 3, 0x11, 1
        ]));
        foreach (var table in new[] { Codes[0], Codes[1], Codes[2], Codes[3] })
          parts.AddRange(Marker(0xC4, table.Raw));
        parts.AddRange(Marker(0xDA, Convert.FromHexString("03010002110311003f00")));
        return parts.ToArray();
      }

      static byte[] Marker(byte code, byte[] payload)
      {
        int length = payload.Length + 2;
        return [0xFF, code, (byte)(length >> 8), (byte)length, .. payload];
      }
    }
  }

  sealed class KostkaHuffman
  {
    public byte[] Raw { get; }
    public Dictionary<int, (int Code, int Width)> Encode { get; } = [];
    readonly Dictionary<(int Code, int Width), int> decode = [];

    public KostkaHuffman(byte[] data)
    {
      Raw = data;
      int code = 0, position = 17;
      for (int width = 1; width <= 16; width++)
      {
        int count = data[width];
        for (int i = 0; i < count; i++)
        {
          int symbol = data[position++];
          Encode[symbol] = (code, width);
          decode[(code, width)] = symbol;
          code++;
        }
        code <<= 1;
      }
    }

    public (int Symbol, int Width)? Match(int bits, int available)
    {
      for (int width = 1; width <= Math.Min(available, 16); width++)
        if (decode.TryGetValue((bits >> (available - width), width), out int symbol))
          return (symbol, width);
      if (available >= 16) throw new InvalidOperationException("Invalid Huffman code in the image scan.");
      return null;
    }
  }
}
