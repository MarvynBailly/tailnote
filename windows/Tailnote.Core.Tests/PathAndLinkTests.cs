using Tailnote.Core;

namespace Tailnote.Core.Tests;

public class PathTests
{
    [Theory]
    [InlineData("Groceries: week", "Groceries- week")]
    [InlineData("a/b\\c*d?e\"f<g>h|i", "a-b-c-d-e-f-g-h-i")]
    [InlineData("trailing dots...", "trailing dots")]
    [InlineData("trailing spaces   ", "trailing spaces")]
    [InlineData("mixed . . ", "mixed")]
    [InlineData("", "Untitled")]
    [InlineData("   ", "Untitled")]
    [InlineData("...", "Untitled")]
    [InlineData("tab\there", "tab-here")]
    [InlineData("Ünïcödé ✓", "Ünïcödé ✓")]
    public void SanitizesTitles(string title, string expected)
    {
        Assert.Equal(expected, VaultPath.SanitizeName(title));
        Assert.True(VaultPath.IsValidSegment(expected + ".md"));
    }

    [Fact]
    public void SanitizeNormalizesToNfc()
    {
        var decomposed = "Café";
        Assert.Equal("Café", VaultPath.SanitizeName(decomposed));
    }

    [Fact]
    public void LongTitlesFitASegment()
    {
        var name = VaultPath.SanitizeName(new string('x', 300));
        Assert.True(name.Length <= VaultPath.MaxGeneratedName);
        Assert.True(VaultPath.IsValidSegment(name + " 99.md"));
    }

    [Fact]
    public void TakenNamesGetANumber()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Inbox/Idea.md", "Inbox/idea 2.md" };
        Assert.Equal("Inbox/Idea 3.md", VaultPath.Unique("Inbox", "Idea", ".md", taken.Contains));
        Assert.Equal("Other.md", VaultPath.Unique("", "Other", ".md", taken.Contains));
    }

    [Theory]
    [InlineData("/a.md", false)]
    [InlineData("a/../b.md", false)]
    [InlineData("a:b.md", false)]
    [InlineData("trail.", false)]
    [InlineData("trail /x.md", false)]
    [InlineData(".git/config", false)]
    [InlineData("a//b.md", false)]
    [InlineData("a/", false)]
    [InlineData("Projects/Ideas.md", true)]
    [InlineData("_attachments/2026/12/k3j9x0aa2mzq.png", true)]
    [InlineData("Folder/.keep", true)]
    public void ValidatesPaths(string path, bool ok) => Assert.Equal(ok, VaultPath.IsValid(path));

    [Fact]
    public void SegmentLongerThan120IsInvalid()
    {
        Assert.False(VaultPath.IsValid(new string('x', 121)));
        Assert.True(VaultPath.IsValid(new string('x', 120)));
    }

    [Fact]
    public void HiddenEntries()
    {
        Assert.True(VaultPath.IsHidden("_attachments/2026/12/a.png"));
        Assert.True(VaultPath.IsHidden("Folder/.keep"));
        Assert.False(VaultPath.IsHidden("Folder/Note.md"));
    }

    [Fact]
    public void ConflictCopyName()
    {
        var when = new DateTime(2026, 12, 15, 9, 0, 0);
        var p = VaultPath.ConflictPath("Projects/Ideas.md", when, "desk-pc", _ => false);
        Assert.Equal("Projects/Ideas (conflict 2026-12-15 desk-pc).md", p);
        Assert.Equal("Ideas", VaultPath.ConflictOriginalTitle(VaultPath.Title(p)));
        Assert.True(VaultPath.IsConflictCopy(p));
        Assert.False(VaultPath.IsConflictCopy("Projects/Ideas.md"));
        var p2 = VaultPath.ConflictPath("Ideas.md", when, "desk-pc", x => x == "Ideas (conflict 2026-12-15 desk-pc).md");
        Assert.Equal("Ideas (conflict 2026-12-15 desk-pc) 2.md", p2);
        Assert.Equal("Ideas", VaultPath.ConflictOriginalTitle(VaultPath.Title(p2)));
    }

    [Fact]
    public void AttachmentPaths()
    {
        var p = VaultPath.NewAttachmentPath(new DateTime(2026, 12, 15), "PNG");
        Assert.Matches(@"^_attachments/2026/12/[a-z0-9]{12}\.png$", p);
        Assert.EndsWith(".jpg", VaultPath.NewAttachmentPath(DateTime.UtcNow, ".jpeg"));
    }

    [Theory]
    [InlineData("Projects/Note.md", "/_attachments/2026/12/a.png", "_attachments/2026/12/a.png")]
    [InlineData("Projects/Note.md", "pic.png", "Projects/pic.png")]
    [InlineData("Projects/Sub/Note.md", "../pic%20one.png", "Projects/pic one.png")]
    [InlineData("Note.md", "../escape.png", null)]
    [InlineData("Note.md", "https://example.com/a.png", null)]
    public void ResolvesRelativeTargets(string note, string target, string? expected) =>
        Assert.Equal(expected, VaultPath.ResolveRelative(note, target));
}

public class LinkTests
{
    private static readonly string[] Notes =
    {
        "Ideas.md",
        "Projects/Ideas.md",
        "Projects/Launcher/Ideas.md",
        "Archive/Old/ideas.md",
        "Home/Groceries.md",
        "B/Plan.md",
        "A/Plan.md",
        "_attachments/Hidden.md",
    };

    [Fact]
    public void PrefersSameFolder() =>
        Assert.Equal("Projects/Launcher/Ideas.md", Links.Resolve(Notes, "Projects/Launcher/Readme.md", "Ideas"));

    [Fact]
    public void ThenShortestPath() =>
        Assert.Equal("Ideas.md", Links.Resolve(Notes, "Home/Groceries.md", "ideas"));

    [Fact]
    public void ThenAlphabetical() =>
        Assert.Equal("A/Plan.md", Links.Resolve(Notes, "Home/Groceries.md", "Plan"));

    [Fact]
    public void ComparesCaseInsensitively() =>
        Assert.Equal("Home/Groceries.md", Links.Resolve(Notes, "Ideas.md", "GROCERIES"));

    [Fact]
    public void PathLinks()
    {
        Assert.Equal("Projects/Launcher/Ideas.md", Links.Resolve(Notes, "Ideas.md", "projects/launcher/Ideas"));
        Assert.Null(Links.Resolve(Notes, "Ideas.md", "Nope/Ideas"));
    }

    [Fact]
    public void MissingAndHidden()
    {
        Assert.Null(Links.Resolve(Notes, "Ideas.md", "Missing"));
        Assert.Null(Links.Resolve(Notes, "Ideas.md", "Hidden"));
    }

    [Fact]
    public void NewNoteForMissingLinkGoesInLinkingFolder()
    {
        Assert.Equal("Projects/New idea.md", Links.NewNotePathFor("Projects/Ideas.md", "New idea"));
        Assert.Equal("Root.md", Links.NewNotePathFor("Ideas.md", "Root"));
        Assert.Equal("X/Y/Z.md", Links.NewNotePathFor("Projects/Ideas.md", "X/Y/Z"));
    }

    [Fact]
    public void ParsesWikiLinks()
    {
        var text = "See [[Ideas]] and [[Projects/Plan|the plan]], not [[]] or [single].";
        var links = Links.FindWikiLinks(text).ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal("Ideas", links[0].Target);
        Assert.Null(links[0].Alias);
        Assert.Equal("Ideas", text.Substring(links[0].DisplayStart, links[0].DisplayLength));
        Assert.Equal("Projects/Plan", links[1].Target);
        Assert.Equal("the plan", links[1].Display);
        Assert.Equal("the plan", text.Substring(links[1].DisplayStart, links[1].DisplayLength));
    }
}
