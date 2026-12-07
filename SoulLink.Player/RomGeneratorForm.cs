using System.ComponentModel;
using System.Diagnostics;

namespace SoulLink.Player;

internal sealed class RomGeneratorForm : ToolWindow
{
    private const string DefaultLibrary = @"C:\MARPIE\Games\Pokemon";
    private readonly RomGenerator generator = new();
    private readonly DashboardComboBox roms = new() { Dock = DockStyle.Fill, AccessibleName = "Basis-ROM" };
    private readonly TextBox jar = PathField("PokeRandoZX.jar");
    private readonly TextBox settings = PathField("Randomsetting.rnqs");
    private readonly NumericUpDown number = NumberField("Run-Nummer", 1);
    private readonly NumericUpDown count = NumberField("Anzahl der ROMs", 3);
    private readonly Label output = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TextBox preview = new()
    {
        Name = "RomOutputPreview",
        AccessibleName = "Ausgabevorschau",
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        WordWrap = false,
        ScrollBars = ScrollBars.Both,
        BackColor = DashboardTheme.Background,
        ForeColor = DashboardTheme.Text,
    };
    private readonly Label feedback = new() { Dock = DockStyle.Fill, Name = "RomFeedback" };
    private readonly Button generate = Action("ROMs erstellen", DashboardTheme.Accent);
    private readonly Button cancel = Action("Abbrechen");
    private readonly Button openFolder = Action("Ergebnis öffnen");
    private readonly TableLayoutPanel fields;
    private string jarPath = "";
    private string settingsPath = "";
    private CancellationTokenSource? generation;
    private string? lastResult;

    public RomGeneratorForm() : base("ROM-Generator", new Size(740, 519))
    {
        var card = new ToolCard { Dock = DockStyle.Fill };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 145));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        this.fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 4, Margin = new Padding(0) };
        this.fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 174));
        this.fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        this.fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < this.fields.RowCount; row++) this.fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));

        this.AddPicker(0, "Basis-ROM", this.roms, "ROM wählen …", this.ChooseRom);
        this.AddPicker(1, "Randomizer", this.jar, "JAR wählen …", this.ChooseJar);
        this.AddPicker(2, "Einstellungen", this.settings, "Datei wählen …", this.ChooseSettings);
        var numbers = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        numbers.Controls.AddRange([this.number, FieldLabel("Anzahl der ROMs"), this.count]);
        this.fields.Controls.Add(FieldLabel("Run-Nummer"), 0, 3);
        this.fields.Controls.Add(numbers, 1, 3);
        this.fields.SetColumnSpan(numbers, 2);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        this.generate.Name = "GenerateRoms";
        this.generate.Click += async (_, _) => await this.GenerateAsync();
        this.cancel.Click += (_, _) => this.generation?.Cancel();
        this.openFolder.Click += (_, _) => this.OpenResult();
        actions.Controls.AddRange([this.generate, this.cancel, this.openFolder]);
        layout.Controls.Add(this.fields, 0, 0);
        layout.Controls.Add(FieldLabel("Ausgabevorschau"), 0, 1);
        layout.Controls.Add(this.output, 0, 2);
        layout.Controls.Add(this.preview, 0, 3);
        layout.Controls.Add(this.feedback, 0, 4);
        layout.Controls.Add(actions, 0, 5);
        card.Controls.Add(layout);
        this.Body.Controls.Add(card);

        this.roms.SelectedIndexChanged += (_, _) => this.UpdatePreview();
        this.number.ValueChanged += (_, _) => this.UpdatePreview();
        this.count.ValueChanged += (_, _) => this.UpdatePreview();
        this.Shown += (_, _) => this.LoadDefaults();
        this.UpdatePreview();
    }

    private RomBatch? Batch => this.roms.SelectedItem is RomChoice rom
        ? new RomBatch(rom.Path, this.jarPath, this.settingsPath, (int)this.number.Value, (int)this.count.Value)
        : null;

    public static void Open(Form owner)
    {
        using var generator = new RomGeneratorForm();
        generator.ShowDialog(owner);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (this.generation is null) return;
        this.generation.Cancel();
        e.Cancel = e.CloseReason == CloseReason.UserClosing;
    }

    private static Label FieldLabel(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };

    private static TextBox PathField(string placeholder) => new()
    {
        AccessibleName = placeholder,
        PlaceholderText = placeholder,
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BackColor = DashboardTheme.Background,
        ForeColor = DashboardTheme.Text,
    };

    private static NumericUpDown NumberField(string label, int value) => new()
    {
        AccessibleName = label,
        Minimum = 1,
        Maximum = int.MaxValue,
        Value = value,
        Width = 92,
        BackColor = DashboardTheme.Background,
        ForeColor = DashboardTheme.Text,
    };

    private void AddPicker(int row, string label, Control field, string action, Action choose)
    {
        var button = Action(action);
        button.Click += (_, _) => choose();
        this.fields.Controls.Add(FieldLabel(label), 0, row);
        this.fields.Controls.Add(field, 1, row);
        this.fields.Controls.Add(button, 2, row);
    }

    private void LoadDefaults()
    {
        try
        {
            foreach (string rom in RomGenerator.FindBaseRoms(DefaultLibrary)) this.roms.Items.Add(new RomChoice(rom));
            this.roms.SelectedItem = this.roms.Items.OfType<RomChoice>().FirstOrDefault(rom => RomGenerator.OutputExtension(rom.Path) == ".gba")
                ?? this.roms.Items.OfType<RomChoice>().FirstOrDefault();
            if (RomGenerator.FindJar(DefaultLibrary) is { } path) this.SetJar(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { this.SetFeedback(error.Message, DashboardTheme.Danger); }
    }

    private void ChooseRom()
    {
        if (this.PickFile($"Pokémon-ROMs|{RomGenerator.RomPatterns}", (this.roms.SelectedItem as RomChoice)?.Path) is not { } path) return;
        var entry = this.roms.Items.OfType<RomChoice>().FirstOrDefault(rom => StringComparer.OrdinalIgnoreCase.Equals(rom.Path, path));
        if (entry is null)
        {
            entry = new RomChoice(path);
            this.roms.Items.Add(entry);
        }
        this.roms.SelectedItem = entry;
    }

    private void ChooseJar()
    {
        if (this.PickFile("PokeRandoZX|PokeRandoZX.jar", this.jarPath) is not { } path) return;
        try { this.SetJar(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { this.SetFeedback(error.Message, DashboardTheme.Danger); }
    }

    private void ChooseSettings()
    {
        if (this.PickFile("Randomizer-Einstellungen|*.rnqs", File.Exists(this.settingsPath) ? this.settingsPath : this.jarPath) is not { } path) return;
        this.SetSettings(path);
        this.UpdatePreview();
    }

    private string? PickFile(string filter, string? currentPath)
    {
        using var picker = new OpenFileDialog
        {
            Filter = filter,
            CheckFileExists = true,
            InitialDirectory = File.Exists(currentPath) ? Path.GetDirectoryName(currentPath)! : DefaultLibrary,
        };
        return picker.ShowDialog(this) == DialogResult.OK ? picker.FileName : null;
    }

    private void SetJar(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        this.jarPath = path;
        this.jar.Text = Path.GetFileName(path);
        this.jar.AccessibleDescription = path;
        string defaultSettings = Path.Combine(folder, RomGenerator.SettingsName);
        this.SetSettings(File.Exists(defaultSettings) ? defaultSettings : "");
        this.number.Value = RomGenerator.NextRunNumber(folder);
        this.UpdatePreview();
    }

    private void SetSettings(string path)
    {
        this.settingsPath = path;
        this.settings.Text = Path.GetFileName(path);
        this.settings.AccessibleDescription = path;
    }

    private void UpdatePreview()
    {
        if (this.generation is not null) return;
        var batch = this.Batch;
        bool jarAvailable = File.Exists(this.jarPath);
        this.output.Text = batch is null || !jarAvailable ? "" : batch.FolderPath;
        var names = batch is null ? [] : Enumerable.Range(1, Math.Min(batch.Count, 5)).Select(batch.FileName).ToList();
        if (batch is { Count: > 5 }) names.Add($"…  {batch.FileName(batch.Count)}");
        this.preview.Lines = [.. names];

        string problem = batch is null || !File.Exists(batch.BaseRom) || RomGenerator.OutputExtension(batch.BaseRom) is null
            ? "Wähle eine vorhandene Basis-ROM aus."
            : !jarAvailable ? "Wähle PokeRandoZX.jar aus."
            : !File.Exists(batch.Settings) ? "Wähle eine .rnqs-Datei aus."
            : Path.Exists(batch.FolderPath) ? $"{batch.FolderName} existiert bereits. Wähle eine andere Run-Nummer." : "";
        this.generate.Enabled = problem.Length == 0;
        this.cancel.Enabled = false;
        this.openFolder.Enabled = this.lastResult is not null;
        this.SetFeedback(problem, DashboardTheme.Muted);
    }

    private async Task GenerateAsync()
    {
        if (this.generation is not null || this.Batch is not { } batch) return;
        using var operation = new CancellationTokenSource();
        this.generation = operation;
        this.fields.Enabled = this.generate.Enabled = this.openFolder.Enabled = false;
        this.cancel.Enabled = true;
        var progress = new Progress<int>(player =>
        {
            if (this.generation == operation)
                this.SetFeedback($"Erstelle ROM {player} von {batch.Count} …", DashboardTheme.Muted);
        });
        string message;
        Color color;
        try
        {
            this.lastResult = await this.generator.GenerateAsync(batch, progress, operation.Token);
            string copies = batch.Count == 1 ? "1 ROM-Datei" : $"{batch.Count} ROM-Dateien";
            message = $"{copies} in {batch.FolderName} erstellt.";
            color = DashboardTheme.Accent;
            if (!this.IsDisposed && !this.TryOpenResult(out string? error)) message += $"\n{error}";
        }
        catch (OperationCanceledException)
        {
            message = "ROM-Erstellung abgebrochen.";
            color = DashboardTheme.Muted;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            message = error.Message;
            color = DashboardTheme.Danger;
        }
        finally { this.generation = null; }
        if (this.IsDisposed) return;
        this.fields.Enabled = true;
        this.UpdatePreview();
        this.SetFeedback(message, color);
    }

    private void OpenResult()
    {
        if (!this.TryOpenResult(out string? error)) this.SetFeedback(error!, DashboardTheme.Danger);
    }

    private bool TryOpenResult(out string? error)
    {
        try
        {
            if (!Directory.Exists(this.lastResult)) throw new DirectoryNotFoundException("Der Ergebnisordner wurde nicht gefunden.");
            using var explorer = Process.Start(new ProcessStartInfo(this.lastResult!) { UseShellExecute = true });
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            error = $"Ordner konnte nicht geöffnet werden. {exception.Message}";
            return false;
        }
    }

    private void SetFeedback(string message, Color color)
    {
        this.feedback.Text = message;
        this.feedback.ForeColor = color;
    }

    private sealed record RomChoice(string Path)
    {
        public override string ToString() => System.IO.Path.GetFileName(this.Path);
    }
}
