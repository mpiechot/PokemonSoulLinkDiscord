using SoulLink.Player;
using Xunit;

namespace PokeSoulLinkBot.Tests;

public sealed class RomGeneratorTests : IDisposable
{
    private readonly DirectoryInfo library = Directory.CreateTempSubdirectory("soullink-rom-test-");

    [Fact]
    public async Task DiscoversLocalInputsAndPublishesIndependentCopiesWithPreviewNames()
    {
        var batch = this.CreateBatch();
        File.WriteAllText(Path.Combine(this.library.FullName, "game.sav"), "save");
        File.WriteAllText(Path.Combine(this.library.FullName, "Other Game.3ds"), "second base ROM");
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(batch.Jar)!, "Run11"));

        Assert.Equal(batch.Jar, RomGenerator.FindJar(this.library.FullName));
        Assert.Equal([Path.Combine(this.library.FullName, "Other Game.3ds"), batch.BaseRom], RomGenerator.FindBaseRoms(this.library.FullName));
        Assert.Equal(12, RomGenerator.NextRunNumber(Path.GetDirectoryName(batch.Jar)!));

        int calls = 0;
        var generator = new RomGenerator(async (request, output, token) =>
        {
            Assert.Equal(batch, request);
            Assert.False(Directory.Exists(batch.FolderPath));
            await File.WriteAllTextAsync(output, $"randomized {++calls}", token);
        });

        string destination = await generator.GenerateAsync(batch);

        Assert.Equal(batch.FolderPath, destination);
        Assert.Equal("Run12", Path.GetFileName(destination));
        Assert.Equal(3, calls);
        Assert.Equal(["Rubin_Run12_Player1.gba", "Rubin_Run12_Player2.gba", "Rubin_Run12_Player3.gba"],
            Directory.EnumerateFiles(destination).Select(path => Path.GetFileName(path)!).Order().ToArray());
        Assert.Equal("base ROM", File.ReadAllText(batch.BaseRom));
        AssertNoStaging(batch);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsExistingRunsIntactEvenIfOneAppearsDuringGeneration(bool existsAtStart)
    {
        var batch = this.CreateBatch();
        string existing = Path.Combine(batch.FolderPath, "existing.gba");
        void WriteExistingRun()
        {
            Directory.CreateDirectory(batch.FolderPath);
            File.WriteAllText(existing, "existing ROM");
        }

        if (existsAtStart) WriteExistingRun();
        int calls = 0;
        var generator = new RomGenerator(async (_, output, token) =>
        {
            if (++calls == 1) WriteExistingRun();
            await File.WriteAllTextAsync(output, $"randomized {calls}", token);
        });

        await Assert.ThrowsAsync<IOException>(() => generator.GenerateAsync(batch));

        Assert.Equal(existsAtStart ? 0 : batch.Count, calls);
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(batch.FolderPath)));
        Assert.Equal("existing ROM", File.ReadAllText(existing));
        AssertNoStaging(batch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleansIncompleteBatchesAfterFailedOrIdenticalOutput(bool duplicate)
    {
        var batch = this.CreateBatch();
        int calls = 0;
        var generator = new RomGenerator(async (_, output, token) =>
        {
            if (++calls == 1 || duplicate) await File.WriteAllTextAsync(output, "same ROM", token);
        });

        await Assert.ThrowsAsync<InvalidDataException>(() => generator.GenerateAsync(batch));

        Assert.Equal(2, calls);
        Assert.False(Path.Exists(batch.FolderPath));
        AssertNoStaging(batch);
    }

    [Fact]
    public async Task RemovesPartialOutputsOnCancellation()
    {
        var batch = this.CreateBatch();
        using var cancellation = new CancellationTokenSource();
        var generator = new RomGenerator(async (_, output, token) =>
        {
            await File.WriteAllTextAsync(output, "partial ROM", token);
            cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.GenerateAsync(batch, cancellationToken: cancellation.Token));

        Assert.False(Path.Exists(batch.FolderPath));
        AssertNoStaging(batch);
    }

    public void Dispose() => this.library.Delete(recursive: true);

    private RomBatch CreateBatch()
    {
        string baseRom = Path.Combine(this.library.FullName, "Pokemon - Rubin-Edition (Germany).gba");
        File.WriteAllText(baseRom, "base ROM");
        string folder = this.library.CreateSubdirectory("PokeRandoZX-v4_6_0").FullName;
        string jar = Path.Combine(folder, RomGenerator.JarName);
        string settings = Path.Combine(folder, RomGenerator.SettingsName);
        File.WriteAllText(jar, "randomizer");
        File.WriteAllText(settings, "settings");
        return new RomBatch(baseRom, jar, settings, 12, 3);
    }

    private static void AssertNoStaging(RomBatch batch) =>
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(batch.Jar)!, ".soullink-roms-*"));
}
