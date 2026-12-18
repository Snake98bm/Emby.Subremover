using System.Text;
using Emby.Subremover.Finder.Core;
using Xunit;

namespace SubToolsFinder.Tests;

/// <summary>Builds small RAR 4 archives with stored (not packed) files, the way WinRAR writes them, for the tests.</summary>
internal static class Rar4
{
    public static byte[] Build(params (string Name, byte[] Data, bool Encrypted)[] files)
    {
        var o = new List<byte>();
        o.AddRange(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00 });
        Header(o, 0x73, 0x0000, new byte[6]);
        foreach (var (name, data, encrypted) in files)
        {
            var n = Encoding.UTF8.GetBytes(name);
            var body = new List<byte>();
            body.AddRange(BitConverter.GetBytes((uint)data.Length)); // packed size
            body.AddRange(BitConverter.GetBytes((uint)data.Length)); // unpacked size
            body.Add(2);                                              // made on Windows
            body.AddRange(BitConverter.GetBytes(Crc32(data)));
            body.AddRange(BitConverter.GetBytes(0x5A8C0000u));        // DOS time
            body.Add(29);                                             // version to unpack
            body.Add(0x30);                                           // stored
            body.AddRange(BitConverter.GetBytes((ushort)n.Length));
            body.AddRange(BitConverter.GetBytes(0x20u));              // archive attribute
            body.AddRange(n);
            Header(o, 0x74, (ushort)(0x8000 | (encrypted ? 0x04 : 0)), body.ToArray());
            o.AddRange(data);
        }
        o.AddRange(new byte[] { 0xC4, 0x3D, 0x7B, 0x00, 0x40, 0x07, 0x00 });
        return o.ToArray();
    }

    public static byte[] Build(params (string Name, string Text)[] files) =>
        Build(files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Text), false)).ToArray());

    private static void Header(List<byte> o, byte type, ushort flags, byte[] rest)
    {
        var h = new List<byte> { type };
        h.AddRange(BitConverter.GetBytes(flags));
        h.AddRange(BitConverter.GetBytes((ushort)(7 + rest.Length)));
        h.AddRange(rest);
        o.AddRange(BitConverter.GetBytes((ushort)(Crc32(h.ToArray()) & 0xFFFF)));
        o.AddRange(h);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}

public class RarSubtitlesTests
{
    private const string Srt = "1\n00:00:01,000 --> 00:00:02,000\nHello there.\n";

    [Fact]
    public void A_rar_is_refused_while_rar_files_are_not_allowed()
    {
        var rar = Rar4.Build(("Movie.srt", Srt));
        var ex = Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(rar, null, null, false, allowRar: false));
        Assert.Contains("RAR files aren't allowed", ex.Message);
    }

    [Fact]
    public void The_srt_is_taken_out_of_a_rar_when_allowed()
    {
        var rar = Rar4.Build(("Movie.srt", Srt));
        Assert.Equal(Srt, Encoding.UTF8.GetString(ZipSubtitles.Pick(rar, null, null, false, allowRar: true)));
    }

    [Fact]
    public void A_season_pack_rar_gives_the_episode()
    {
        var rar = Rar4.Build(("Night.Court.S01E01.srt", Srt + "one"), ("Night.Court.S01E02.srt", Srt + "two"));
        Assert.EndsWith("two", Encoding.UTF8.GetString(ZipSubtitles.Pick(rar, 1, 2, true, allowRar: true)));
        Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(rar, 1, 9, true, allowRar: true));
    }

    [Fact]
    public void Hidden_and_path_tricks_in_a_rar_are_passed_over()
    {
        var rar = Rar4.Build(("../../evil.srt", Srt + "a"), ("C:\\Windows\\x.srt", Srt + "b"), (".hidden.srt", Srt + "c"), ("Movie.srt", Srt + "real"));
        Assert.EndsWith("real", Encoding.UTF8.GetString(ZipSubtitles.Pick(rar, null, null, false, allowRar: true)));
    }

    [Fact]
    public void A_program_named_srt_in_a_rar_is_refused()
    {
        var exe = new byte[] { (byte)'M', (byte)'Z', 0x90, 0, 3, 0, 0, 0 }.Concat(Encoding.ASCII.GetBytes("This program cannot be run in DOS mode")).ToArray();
        var rar = Rar4.Build(("Movie.srt", exe, false));
        var ex = Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(rar, null, null, false, allowRar: true));
        Assert.Contains("Windows program", ex.Message);
    }

    [Fact]
    public void A_password_protected_rar_is_refused()
    {
        var rar = Rar4.Build(("Movie.srt", Encoding.UTF8.GetBytes(Srt), true));
        var ex = Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(rar, null, null, false, allowRar: true));
        Assert.Contains("password", ex.Message);
    }

    [Fact]
    public void A_damaged_rar_is_the_subtitles_fault()
    {
        var bytes = Encoding.ASCII.GetBytes("Rar!\x1a\x07\x00 this is not really an archive at all");
        Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(bytes, null, null, false, allowRar: true));
    }

    [Fact]
    public void A_rar_without_srt_names_what_it_has()
    {
        var rar = Rar4.Build(("Movie.exe", "x"), ("Movie.ass", "y"));
        var ex = Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(rar, null, null, false, allowRar: true));
        Assert.Contains(".exe", ex.Message);
    }
}

public class SubtitleContentTests
{
    private const string Srt = "1\r\n00:00:01,000 --> 00:00:02,500\r\nHello there.\r\n\r\n";

    [Fact]
    public void Subtitle_text_in_utf8_utf16_and_old_codepages_passes()
    {
        Assert.Null(SubtitleContent.WhyNot(Encoding.UTF8.GetBytes(Srt + "Café ñandú\r\n")));
        Assert.Null(SubtitleContent.WhyNot(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Srt)).ToArray()));
        Assert.Null(SubtitleContent.WhyNot(new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes(Srt)).ToArray()));
        Assert.Null(SubtitleContent.WhyNot(new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes(Srt)).ToArray()));
        Assert.Null(SubtitleContent.WhyNot(Encoding.ASCII.GetBytes(Srt).Concat(new byte[] { 0xE9, 0xE8, 0xF1 }).ToArray())); // Latin-1 / 1252
    }

    [Theory]
    [InlineData(new byte[] { (byte)'M', (byte)'Z', 0x90 }, "Windows program")]
    [InlineData(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2 }, "Linux program")]
    [InlineData(new byte[] { 0xCF, 0xFA, 0xED, 0xFE, 7 }, "macOS program")]
    [InlineData(new byte[] { (byte)'#', (byte)'!', (byte)'/', (byte)'b' }, "script")]
    [InlineData(new byte[] { (byte)'P', (byte)'K', 3, 4 }, "zip")]
    [InlineData(new byte[] { 0x1F, 0x8B, 8 }, "gzip")]
    public void Programs_scripts_and_archives_are_refused_whatever_they_are_named(byte[] start, string what)
    {
        var bytes = start.Concat(Encoding.ASCII.GetBytes(Srt)).ToArray();
        Assert.Contains(what, SubtitleContent.WhyNot(bytes));
    }

    [Fact]
    public void Binary_bytes_are_refused()
    {
        var withNul = Encoding.ASCII.GetBytes(Srt).Concat(new byte[] { 0, 1, 2 }).ToArray();
        Assert.Contains("NUL", SubtitleContent.WhyNot(withNul));
        var controls = Encoding.ASCII.GetBytes(Srt).Concat(Enumerable.Repeat((byte)0x03, 10)).ToArray();
        Assert.Contains("control", SubtitleContent.WhyNot(controls));
    }

    [Fact]
    public void Text_without_timed_lines_is_refused()
    {
        Assert.Contains("timed lines", SubtitleContent.WhyNot(Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>")));
        Assert.NotNull(SubtitleContent.WhyNot(Array.Empty<byte>()));
    }

    [Theory]
    [InlineData("Movie.srt", true)]
    [InlineData("Subs/English/Movie.srt", true)]
    [InlineData("../Movie.srt", false)]
    [InlineData("a/../../Movie.srt", false)]
    [InlineData("/etc/Movie.srt", false)]
    [InlineData("C:\\Movie.srt", false)]
    [InlineData(".Movie.srt", false)]
    [InlineData("._Movie.srt", false)]
    [InlineData("__MACOSX/Movie.srt", false)]
    [InlineData(".hidden/Movie.srt", false)]
    [InlineData("Mo\u0001vie.srt", false)]
    public void Only_plain_names_inside_an_archive_are_read(string name, bool ok) =>
        Assert.Equal(ok, SubtitleContent.PlainArchiveName(name));

    [Fact]
    public void A_program_named_srt_in_a_zip_is_refused()
    {
        using var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, true))
        using (var s = zip.CreateEntry("Movie.srt").Open())
            s.Write(new byte[] { (byte)'M', (byte)'Z', 0x90, 0, 3 });
        var ex = Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(memory.ToArray(), null, null, false));
        Assert.Contains("Windows program", ex.Message);
    }

    [Fact]
    public void A_plain_download_that_is_a_program_is_refused()
    {
        var ex = Assert.Throws<UnusableDownloadException>(() => ZipSubtitles.Pick(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }, null, null, false));
        Assert.Contains("Linux program", ex.Message);
    }
}
