using System.IO;
using System.Linq;
using GilDelta.Characters;
using GilDelta.Events;
using GilDelta.Storage;
using GilDelta.Wallet;

namespace GilDelta.Tests.Storage;

/// <summary>History files this build cannot read must never be replaced by what little it did read.</summary>
public class UnreadableFileTests : IDisposable
{
    private const string GoodRow =
        "{\"v\":1,\"ts\":\"2026-12-01T10:00:00+08:00\",\"wallet\":{\"kind\":\"Self\",\"id\":\"\"},\"amount\":5,\"category\":\"Misc\"}";

    private readonly string _dir = Directory.CreateTempSubdirectory("GilDeltaTests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string FileWith(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData("{\"v\":1,\"ts\":\"2026-12-01T10:00:00+08:00\",\"wallet\":null,\"amount\":5,\"category\":\"Misc\"}")]
    [InlineData("{\"v\":1,\"ts\":\"2026-12-01T10:00:00+08:00\",\"amount\":5,\"category\":\"Misc\"}")]
    public void An_event_row_without_a_wallet_is_skipped_and_counted(string bad)
    {
        var store = new EventStore(FileWith("1001.jsonl", $"{GoodRow}\n{bad}\n{GoodRow}\n"), 1001);

        Assert.Equal(2, store.LoadAll().Count());
        Assert.Equal(1, store.LastLoadSkipped);
        Assert.Equal(2, store.LastLoadFirstSkipped);
    }

    [Fact]
    public void A_file_that_was_not_read_may_not_be_replaced()
    {
        var files = new LoadedFiles();
        var existing = FileWith("1001.jsonl", GoodRow);

        Assert.False(files.MayReplace(existing));
        files.MarkLoaded(existing);
        Assert.True(files.MayReplace(existing));
    }

    [Fact]
    public void A_file_that_did_not_exist_stays_ours_once_we_created_it()
    {
        var files = new LoadedFiles();
        var path = Path.Combine(_dir, "2002.jsonl");

        Assert.True(files.MayReplace(path));
        File.WriteAllText(path, GoodRow);
        Assert.True(files.MayReplace(path));
    }

    [Theory]
    [InlineData("not json", false)]
    [InlineData("null", false)]
    [InlineData("[null,{\"cid\":1001,\"at\":\"2026-12-01T10:00:00+08:00\",\"wallets\":[null,{\"kind\":\"Self\",\"id\":null,\"amount\":7}]}]", false)]
    [InlineData("[{\"cid\":1001,\"at\":\"2026-12-01T10:00:00+08:00\",\"wallets\":[{\"kind\":\"Self\",\"id\":\"\",\"amount\":7}]}]", true)]
    public void The_wallet_cache_reports_whether_it_was_read_completely(string json, bool complete)
    {
        var store = new WalletSnapshotStore();

        Assert.Equal(complete, store.LoadFrom(json));
        if (json[0] == '[') Assert.Equal(7, store.All.Single().Total);
    }

    [Theory]
    [InlineData("not json", false)]
    [InlineData("[null,{\"cid\":1001,\"name\":null,\"world\":\"W\"}]", false)]
    [InlineData("[{\"cid\":1001,\"name\":\"N\",\"world\":\"W\"}]", true)]
    public void The_roster_reports_whether_it_was_read_completely(string json, bool complete)
    {
        var registry = new CharacterRegistry();

        Assert.Equal(complete, registry.LoadFrom(json));
        if (json[0] == '[') Assert.Equal(1, registry.Count);
    }

    [Fact]
    public void An_atomic_write_keeps_the_text_exactly_and_leaves_no_temp_behind()
    {
        var path = FileWith("wallets.json", "old");
        AtomicFile.WriteAllText(path, "中文\nline");

        Assert.Equal(System.Text.Encoding.UTF8.GetBytes("中文\nline"), File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_replace_that_fails_keeps_the_old_file()
    {
        var path = FileWith("wallets.json", "old");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => AtomicFile.WriteAllText(path, "new"));

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }
}
