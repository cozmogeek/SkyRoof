using System.Text;
using FluentAssertions;
using SkyRoof;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Imaging;
using Xunit;

namespace VE3NEA.Dsp.Tests
{
  /// <summary>
  /// Marina sends one JPEG or PNG as numbered base64 IMG chunks. What is under test is the
  /// reassembly this repo owns: packet parsing, gap fill, partial recovery, and combining passes.
  /// </summary>
  public class MarinaImageTests
  {
    static readonly byte[] Png = MakePng();

    static SignalParams GfskAx25 =>
      new(Baud: 9600, Modulation.GFSK, Framing.AX25G3RUH, SampleRate: 48000, Deviation: 2400);

    [Fact]
    public void MarinaTelemetry_BuildsTheImageAssembler()
    {
      using var decoder = new TelemetryDecocder(GfskAx25, MarinaImageAssembler.NoradId, telemetry: true,
        sstv: false, fmEngine: null);

      decoder.Images.Should().BeOfType<MarinaImageAssembler>();
    }

    [Fact]
    public void OtherSatellite_DoesNotBuildTheMarinaAssembler()
    {
      using var decoder = new TelemetryDecocder(GfskAx25, noradId: 1, telemetry: true, sstv: false,
        fmEngine: null);

      (decoder.Images is MarinaImageAssembler).Should().BeFalse();
    }

    [Fact]
    public void ParsesAnAx25MarinaFrame()
    {
      var frame = Ax25(Packet(Png, "0000F8F8", 1, 2, 16));

      MarinaImageAssembler.TryParseFrame(frame, out var packet).Should().BeTrue();
      packet.Uid.Should().Be("0000F8F8");
      packet.ImageId.Should().Be(0xF8F8);
      packet.Packet.Should().Be(1);
      packet.Total.Should().Be(2);
    }

    [Fact]
    public void CompletePng_IsByteIdentical()
    {
      var assembler = new MarinaImageAssembler();
      ImageProduct? latest = null;
      assembler.ImageUpdated += product => latest = product;

      foreach (var frame in Frames(Png, "0000F8F8", 16))
        assembler.Push(FrameOf(frame));

      latest.Should().NotBeNull();
      latest!.Complete.Should().BeTrue();
      latest.Jpeg.Should().Equal(Png);
      latest.Width.Should().Be(1);
      latest.Height.Should().Be(1);
      latest.FragmentFormat.Should().Be(MarinaImageAssembler.Format);
    }

    [Fact]
    public void MissingPacket_KeepsLaterBytesInPlaceAndRecoversAPreview()
    {
      var assembler = new MarinaImageAssembler();
      ImageProduct? latest = null;
      assembler.ImageUpdated += product => latest = product;

      var frames = Frames(Png, "AA01", 16).ToList();
      for (int i = 0; i < frames.Count; i++)
        if (i != 1) assembler.Push(FrameOf(frames[i]));

      latest.Should().NotBeNull();
      latest!.Complete.Should().BeFalse();
      latest.FragmentsReceived.Should().Be(frames.Count - 1);
      latest.FirstGapOffset.Should().Be(16);
      MarinaImageAssembler.DetectFormat(latest.Jpeg).Should().Be("png");
    }

    [Fact]
    public void Combine_FillsAGapFromAnEarlierPass()
    {
      var first = new MarinaImageAssembler();
      ImageProduct? pass = null;
      first.ImageUpdated += product => pass = product;
      var frames = Frames(Png, "0000F8F8", 16).ToList();
      first.Push(FrameOf(frames[0]));

      var second = Frames(Png, "0000F8F8", 16).Skip(1)
        .Select(bytes =>
        {
          MarinaImageAssembler.TryParseFrame(bytes, out var packet).Should().BeTrue();
          return new ImageFragment(packet.Packet, FragmentBytes(packet), 0);
        })
        .ToList();

      var merged = MarinaImageAssembler.Combine([pass!.Fragments, second], pass.ImageId, pass.Source);
      merged.Complete.Should().BeTrue();
      merged.Jpeg.Should().Equal(Png);
    }

    static IEnumerable<byte[]> Frames(byte[] data, string uid, int size)
    {
      int total = (data.Length + size - 1) / size;
      for (int i = 0; i < total; i++)
        yield return Ax25(Packet(data, uid, i + 1, total, size));
    }

    static string Packet(byte[] data, string uid, int packet, int total, int size)
    {
      int offset = (packet - 1) * size;
      int length = Math.Min(size, data.Length - offset);
      return $"IMG,261226,{uid},{packet},{total},{Convert.ToBase64String(data, offset, length)}";
    }

    static byte[] Ax25(string info)
    {
      var body = Encoding.ASCII.GetBytes(info);
      var frame = new byte[16 + body.Length];
      Address("CQ", last: false).CopyTo(frame, 0);
      Address("OM9MAR", last: true).CopyTo(frame, 7);
      frame[14] = 0x03;
      frame[15] = 0xF0;
      body.CopyTo(frame, 16);
      return frame;
    }

    static byte[] Address(string call, bool last)
    {
      var addr = new byte[7];
      for (int i = 0; i < 6; i++) addr[i] = (byte)((i < call.Length ? call[i] : ' ') << 1);
      addr[6] = (byte)(last ? 0x01 : 0x00);
      return addr;
    }

    static Frame FrameOf(byte[] bytes) => new() { Bytes = bytes, CrcValid = true };

    static byte[] FragmentBytes(MarinaPacket packet)
    {
      var bytes = new byte[2 + packet.Data.Length];
      bytes[0] = (byte)(packet.Total >> 8);
      bytes[1] = (byte)packet.Total;
      packet.Data.CopyTo(bytes, 2);
      return bytes;
    }

    // 1x1 truecolor PNG, small enough to split across several IMG packets.
    static byte[] MakePng() => Convert.FromBase64String(
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
  }
}
