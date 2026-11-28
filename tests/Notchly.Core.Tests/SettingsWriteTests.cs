// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public sealed class SettingsWriteTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "notchly-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void AWriteThatFailsKeepsTheChangeAndLandsOnTheNextFlush()
    {
        var path = Path.Combine(_folder, "settings.json");
        var store = new SettingsStore(path);
        store.Set(DefaultsKey.NotchHoverDelay, 0.7);
        store.Flush();
        Assert.Contains("0.7", File.ReadAllText(path));

        store.Set(DefaultsKey.NotchHoverDelay, 0.9);
        Exception? failure = null;
        store.WriteFailed += e => failure = e;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            store.Flush(); // a scanner holds the file: no exception, no lost change
        Assert.NotNull(failure);
        Assert.Contains("0.7", File.ReadAllText(path));

        store.Flush();
        Assert.Contains("0.9", File.ReadAllText(path));
        store.Dispose();
    }
}

public sealed class SettingsBackupHardeningTests
{
    [Theory]
    [InlineData("{\"schemaVersion\":\"two\",\"settings\":{}}")]
    [InlineData("{\"schemaVersion\":1.5,\"settings\":{}}")]
    [InlineData("{\"schemaVersion\":null,\"settings\":{}}")]
    public void ABackupWithAnUnreadableVersionIsRefusedWithAMessage(string json)
    {
        var store = SettingsStore.InMemory();
        Assert.Throws<FormatException>(() => SettingsBackup.Import(store, json));
    }

    [Fact]
    public void AnImportedNumberTooBigForAWholeNumberIsClampedNotWrapped()
    {
        var store = SettingsStore.InMemory();
        store.Set(DefaultsKey.NotchHeight, 24);
        store.SetMany(new Dictionary<string, System.Text.Json.Nodes.JsonNode?> { [DefaultsKey.NotchHeight] = System.Text.Json.Nodes.JsonNode.Parse("1e12") });
        Assert.Equal(int.MaxValue, store.GetInt(DefaultsKey.NotchHeight));
    }
}
