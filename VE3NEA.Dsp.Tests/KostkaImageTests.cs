using FluentAssertions;
using SkyRoof;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Imaging;
using Xunit;

namespace VE3NEA.Dsp.Tests
{
  /// <summary>
  /// KOSTKA sends SSDV shortened to 196-byte packets. What is under test is the reassembly this
  /// repo owns: packet parsing, JPEG reconstruction, gap fill, and combining passes.
  /// </summary>
  public class KostkaImageTests
  {
    static SignalParams GfskAx25 =>
      new(Baud: 9600, Modulation.GFSK, Framing.AX25G3RUH, SampleRate: 48000, Deviation: 2400);

    [Fact]
    public void KostkaTelemetry_BuildsTheImageAssembler()
    {
      using var decoder = new TelemetryDecocder(GfskAx25, KostkaImageAssembler.NoradId, telemetry: true,
        sstv: false, fmEngine: null);

      decoder.Images.Should().BeOfType<KostkaImageAssembler>();
    }

    [Fact]
    public void OtherSatellite_DoesNotBuildTheKostkaAssembler()
    {
      using var decoder = new TelemetryDecocder(GfskAx25, noradId: 1, telemetry: true, sstv: false,
        fmEngine: null);

      (decoder.Images is KostkaImageAssembler).Should().BeFalse();
    }

    [Fact]
    public void ParsesAStoredKostkaFrame()
    {
      var frame = Frames()[0];
      var check = KostkaImageAssembler.Check(FrameOf(frame));
      check.Should().NotBeNull();
      check!.Value.Ok.Should().BeTrue();

      var assembler = new KostkaImageAssembler();
      ImageProduct? latest = null;
      assembler.ImageUpdated += product => latest = product;
      assembler.Push(FrameOf(frame));

      latest.Should().NotBeNull();
      latest!.ImageId.Should().Be(13);
      latest.Source.Should().Be("OK0KST");
      latest.Width.Should().Be(320);
      latest.Height.Should().Be(240);
      latest.Fragments.Should().ContainSingle(f => f.Id == 0);
    }

    [Fact]
    public void CompleteImage_MatchesTheGroundDecoder()
    {
      var assembler = new KostkaImageAssembler();
      ImageProduct? latest = null;
      assembler.ImageUpdated += product => latest = product;

      foreach (var frame in Frames())
        assembler.Push(FrameOf(frame));

      latest.Should().NotBeNull();
      latest!.Complete.Should().BeTrue();
      latest.ImageId.Should().Be(13);
      latest.Width.Should().Be(320);
      latest.Height.Should().Be(240);
      latest.FragmentsReceived.Should().Be(66);
      latest.FragmentsExpected.Should().Be(66);
      latest.FragmentFormat.Should().Be(KostkaImageAssembler.Format);
      Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(latest.Jpeg)).ToLowerInvariant()
        .Should().Be("17e8b93fee029d12ed58055e9cf7c92bce3780d40e33b8211de57c24eb25ad61");
    }

    [Fact]
    public void MissingPacket_StillRebuildsAPreview()
    {
      var assembler = new KostkaImageAssembler();
      ImageProduct? latest = null;
      assembler.ImageUpdated += product => latest = product;

      var frames = Frames();
      for (int i = 0; i < frames.Length; i++)
        if (i != 10) assembler.Push(FrameOf(frames[i]));

      latest.Should().NotBeNull();
      latest!.Complete.Should().BeFalse();
      latest.FragmentsReceived.Should().Be(65);
      latest.Jpeg.Should().StartWith(new byte[] { 0xFF, 0xD8 });
      latest.Width.Should().Be(320);
      latest.Height.Should().Be(240);
    }

    [Fact]
    public void Combine_FillsAGapFromAnEarlierPass()
    {
      var first = new KostkaImageAssembler();
      ImageProduct? pass = null;
      first.ImageUpdated += product => pass = product;
      var frames = Frames();
      first.Push(FrameOf(frames[0]));

      var second = new KostkaImageAssembler();
      ImageProduct? restPass = null;
      second.ImageUpdated += product => restPass = product;
      foreach (var frame in frames.Skip(1))
        second.Push(FrameOf(frame));

      var merged = KostkaImageAssembler.Combine([pass!.Fragments, restPass!.Fragments], pass.ImageId, pass.Source);
      merged.Complete.Should().BeTrue();
      merged.FragmentsReceived.Should().Be(66);
      Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(merged.Jpeg)).ToLowerInvariant()
        .Should().Be("17e8b93fee029d12ed58055e9cf7c92bce3780d40e33b8211de57c24eb25ad61");
    }

    static byte[][] Frames()
    {
      string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "kostka_image13_frames.bin");
      byte[] all = File.ReadAllBytes(path);
      all.Length.Should().Be(66 * 200);
      var frames = new byte[66][];
      for (int i = 0; i < frames.Length; i++)
      {
        frames[i] = new byte[200];
        Buffer.BlockCopy(all, i * 200, frames[i], 0, 200);
      }
      return frames;
    }

    static Frame FrameOf(byte[] bytes) => new() { Bytes = bytes, CrcValid = true };
  }
}
