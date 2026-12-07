using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SoulLink.Player;

internal sealed record RomBatch(string BaseRom, string Jar, string Settings, int RunNumber, int Count)
{
    private static readonly Regex RubyEdition = new(@"\b(Rubin|Ruby)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public string FolderName => FormattableString.Invariant($"Run{this.RunNumber}");

    public string FolderPath => Path.Combine(Path.GetDirectoryName(this.Jar)!, this.FolderName);

    public string FileName(int player)
    {
        string title = Path.GetFileNameWithoutExtension(this.BaseRom);
        if (RubyEdition.IsMatch(title)) title = "Rubin";
        return FormattableString.Invariant($"{title}_{this.FolderName}_Player{player}{RomGenerator.OutputExtension(this.BaseRom)}");
    }
}

internal sealed class RomGenerator(Func<RomBatch, string, CancellationToken, Task> randomize)
{
    public const string JarName = "PokeRandoZX.jar";
    public const string SettingsName = "Randomsetting.rnqs";
    public const string RomPatterns = "*.gba;*.gb;*.gbc;*.sgb;*.nds;*.3ds;*.cci;*.cxi;*.cia";

    public RomGenerator() : this(RunRandomizerAsync) { }

    public static string? FindJar(string library) => Directory.Exists(library)
        ? new[] { library }.Concat(Directory.EnumerateDirectories(library, "PokeRandoZX*")
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            .Select(folder => Path.Combine(folder, JarName)).FirstOrDefault(File.Exists)
        : null;

    public static string[] FindBaseRoms(string library) => Directory.Exists(library)
        ? Directory.EnumerateFiles(library).Where(path => OutputExtension(path) is not null)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray()
        : [];

    public static string? OutputExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".gb" or ".gbc" or ".sgb" => ".gbc",
        ".gba" => ".gba",
        ".nds" => ".nds",
        ".3ds" or ".cci" or ".cxi" or ".cia" => ".cxi",
        _ => null,
    };

    public static int NextRunNumber(string outputRoot)
    {
        int lastRun = 0;
        foreach (string folder in Directory.EnumerateFileSystemEntries(outputRoot, "Run*"))
        {
            if (int.TryParse(Path.GetFileName(folder).AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                lastRun = Math.Max(lastRun, number);
        }

        return lastRun == int.MaxValue ? 1 : lastRun + 1;
    }

    public async Task<string> GenerateAsync(RomBatch batch, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (batch.RunNumber < 1 || batch.Count < 1)
            throw new ArgumentOutOfRangeException(nameof(batch), "Run-Nummer und Anzahl müssen größer als null sein.");
        if (OutputExtension(batch.BaseRom) is null || !File.Exists(batch.BaseRom))
            throw new FileNotFoundException("Wähle eine vorhandene Basis-ROM aus.", batch.BaseRom);
        if (!File.Exists(batch.Jar))
            throw new FileNotFoundException("PokeRandoZX.jar wurde nicht gefunden.", batch.Jar);
        if (!File.Exists(batch.Settings))
            throw new FileNotFoundException("Die Randomizer-Einstellungen wurden nicht gefunden.", batch.Settings);

        cancellationToken.ThrowIfCancellationRequested();
        string destination = batch.FolderPath;
        if (Path.Exists(destination)) throw RunExists(batch);

        string staging = Path.Combine(Path.GetDirectoryName(destination)!, $".soullink-roms-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            var hashes = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < batch.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int player = index + 1;
                progress?.Report(player);
                string path = Path.Combine(staging, batch.FileName(player));
                await randomize(batch, path, cancellationToken).ConfigureAwait(false);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                    throw new InvalidDataException($"PokeRandoZX hat keine verwendbare Datei für Spieler {player} erzeugt.");

                await using var rom = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(rom, cancellationToken).ConfigureAwait(false));
                if (!hashes.Add(hash))
                    throw new InvalidDataException($"Die ROM für Spieler {player} ist identisch mit einer vorherigen Kopie. Prüfe die Randomizer-Einstellungen und versuche es erneut.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            try { Directory.Move(staging, destination); }
            catch (IOException) when (Path.Exists(destination)) { throw RunExists(batch); }
            return destination;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static IOException RunExists(RomBatch batch) => new($"{batch.FolderName} existiert bereits. Wähle eine andere Run-Nummer.");

    private static async Task RunRandomizerAsync(RomBatch batch, string output, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("java")
        {
            WorkingDirectory = Path.GetDirectoryName(output)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[]
        {
            "-Djava.awt.headless=true", "-Xmx4096M", "-jar", batch.Jar, "cli", "-s", batch.Settings, "-i", batch.BaseRom, "-o", output,
        }) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            throw new InvalidOperationException("Java wurde nicht gefunden. Installiere Java oder füge es zum Windows-PATH hinzu.", error);
        }

        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        finally { await Task.WhenAll(stdout, stderr).ConfigureAwait(false); }

        if (process.ExitCode != 0)
        {
            string details = (await stderr.ConfigureAwait(false)).Trim();
            if (details.Length == 0) details = (await stdout.ConfigureAwait(false)).Trim();
            string firstLine = details.Split('\n', 2)[0].TrimEnd();
            throw new InvalidOperationException($"PokeRandoZX konnte „{Path.GetFileName(output)}“ nicht erstellen (Exitcode {process.ExitCode}).\n{firstLine}");
        }
    }
}
