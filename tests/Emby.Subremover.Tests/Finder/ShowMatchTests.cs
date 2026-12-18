using Emby.Subremover.Finder.Core;
using Xunit;

namespace SubToolsFinder.Tests;

public class ShowMatchTests
{
    [Theory]
    [InlineData("The Middle", "Malcolm in the Middle")]
    [InlineData("The Middle (2009)", "Malcolm in the Middle")]
    [InlineData("Babylon 5", "Crusade")]
    public void A_folder_naming_another_show_is_caught(string folder, string emby) =>
        Assert.Contains("Identify", ShowMatch.WhyNot(folder, emby));

    [Theory]
    [InlineData("The Middle", "The Middle")]
    [InlineData("The Middle (2009)", "The Middle")]
    [InlineData("Middle, The", "The Middle")]
    [InlineData("The Office (US)", "The Office")]
    [InlineData("Grey's Anatomy", "Grey’s Anatomy")]
    [InlineData("Law & Order", "Law and Order")]
    [InlineData("Agents of S.H.I.E.L.D.", "Marvel's Agents of S.H.I.E.L.D.")]
    [InlineData("Doctor Who 2005", "Doctor Who")]
    [InlineData("Yellowstone [tvdbid-341164]", "Yellowstone")]
    [InlineData("S.W.A.T.", "S.W.A.T. (2017)")]
    public void The_same_show_written_differently_fits(string folder, string emby) =>
        Assert.Null(ShowMatch.WhyNot(folder, emby));

    [Fact]
    public void The_original_title_counts_too() =>
        Assert.Null(ShowMatch.WhyNot("Haus des Geldes", "Money Heist", "La casa de papel", "Haus des Geldes"));

    [Fact]
    public void Nothing_to_compare_is_no_finding() =>
        Assert.Null(ShowMatch.WhyNot("", "Anything"));
}
