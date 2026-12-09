using HeyGenda.Persistence;

namespace HeyGenda.Tests;

/// <summary>AL1-SPEC-0020 CTRL13-03: opened mail attachments do not pile up in %TEMP%\heygenda-open.</summary>
public sealed class OpenedAttachmentsTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "heygenda-opened-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    private string Folder(TimeSpan age)
    {
        var folder = OpenedAttachments.NewFolder(_temp);
        var file = Path.Combine(folder, "report.pdf");
        File.WriteAllText(file, "x");
        var when = DateTime.UtcNow - age;
        File.SetLastWriteTimeUtc(file, when);
        Directory.SetLastWriteTimeUtc(folder, when);
        return folder;
    }

    [Fact]
    public void OldFoldersAreRemovedRecentOnesKept()
    {
        var old = Folder(TimeSpan.FromDays(3));
        var recent = Folder(TimeSpan.FromHours(2));

        Assert.Equal(1, OpenedAttachments.Prune(DateTime.UtcNow, _temp));
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public void AFileStillInUseIsSkippedAndRemovedLater()
    {
        var old = Folder(TimeSpan.FromDays(3));
        using (new FileStream(Path.Combine(old, "report.pdf"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            OpenedAttachments.Prune(DateTime.UtcNow, _temp);
            Assert.True(File.Exists(Path.Combine(old, "report.pdf")));
        }
        OpenedAttachments.Prune(DateTime.UtcNow, _temp);
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void ANewerFileInsideKeepsTheFolder()
    {
        var folder = Folder(TimeSpan.FromDays(3));
        File.WriteAllText(Path.Combine(folder, "edited.docx"), "y"); // written now

        Assert.Equal(0, OpenedAttachments.Prune(DateTime.UtcNow, _temp));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void NothingToDoWithoutTheFolder() => Assert.Equal(0, OpenedAttachments.Prune(DateTime.UtcNow, _temp));
}
