using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using VoltageServer.Data;

namespace VoltageServer.Mac;

/// <summary>Adds a new drink or edits an existing one, including its photo.</summary>
internal sealed class DrinkEditorWindow : Dialog<bool>
{
    private readonly Drink? _existing;
    private byte[]? _sourceBytes;
    private string _sourceLabel = "";
    private ImageProcessor.Result? _processed;
    private bool _removeImage;
    private bool _nameEdited;
    private bool _settingName;
    private bool _colorEdited;
    private bool _settingColor;

    private readonly AutoCompleteBox _brand = new() { FilterMode = AutoCompleteFilterMode.StartsWith, MinimumPrefixLength = 1 };
    private readonly TextBox _flavor = new();
    private readonly TextBox _name = new();
    private readonly CheckBox _sugarFree = new() { Content = "Sugar free" };
    private readonly CheckBox _caffeineFree = new() { Content = "Caffeine free" };
    private readonly TextBox _caffeine = new() { Width = 110, PlaceholderText = "mg" };
    private readonly TextBox _volume = new() { Width = 110, PlaceholderText = "ml" };
    private readonly TextBox _color = new() { Width = 110 };
    private readonly Border _swatch = new() { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80)) };
    private readonly TextBlock _id = Ui.Muted("", 12);
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, Margin = new Thickness(10) };
    private readonly TextBlock _dropHint = new() { Text = "Drop a photo here\nor click to choose", TextAlignment = TextAlignment.Center, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _dropZone;
    private readonly CheckBox _clean = new() { Content = "Clean up grey or black backgrounds", IsChecked = true };
    private readonly TextBlock _imageInfo = Ui.Muted((OperatingSystem.IsLinux() ? "JPG, PNG, WebP, GIF or BMP." : "Any format: JPG, PNG, WebP, HEIC…") + " It's turned into a JPG on a white background.", 12);
    private readonly Button _removeImageButton;
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private readonly Button _save;

    private static readonly IBrush ZoneBorder = new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80));

    public DrinkEditorWindow(Drink? existing)
    {
        _existing = existing;
        Title = existing == null ? "Add drink" : $"Edit {existing.Name}";
        _brand.ItemsSource = App.Store.Brands();

        _dropZone = new Border
        {
            Width = 300, Height = 360,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(2),
            BorderBrush = ZoneBorder,
            Background = Brushes.White,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Panel { Children = { _dropHint, _preview } },
        };
        _dropHint.Foreground = Brushes.Black;
        DragDrop.SetAllowDrop(_dropZone, true);
        _dropZone.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            _dropZone.BorderBrush = Ui.Gold;
        });
        _dropZone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => _dropZone.BorderBrush = ZoneBorder);
        _dropZone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            _dropZone.BorderBrush = ZoneBorder;
            var path = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p != null);
            if (path != null) LoadFile(path);
            else _error.Text = "Couldn't read an image from that. Save it as a file and drop the file instead.";
        });
        _dropZone.PointerPressed += async (_, _) => await ChooseFileAsync();

        _removeImageButton = Ui.Button("Remove photo", RemoveImage);
        _save = Ui.Button(existing == null ? "Add drink" : "Save changes", Save, accent: true);
        _save.IsDefault = true;

        var photo = Ui.Column(8,
            _dropZone,
            Ui.Row(Ui.Button("Choose file…", ChooseFileAsync), Ui.Button("Paste", PasteAsync), _removeImageButton),
            _clean,
            _imageInfo.With(t => { t.MaxWidth = 300; t.HorizontalAlignment = HorizontalAlignment.Left; }),
            Ui.Button("Drink photo guide", OpenPhotoGuide));

        var nameRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        nameRow.Children.Add(Ui.Column(0, Ui.Label("Brand"), _brand));
        nameRow.Children.Add(Ui.Column(0, Ui.Label("Flavour"), _flavor).With(c => Grid.SetColumn(c, 2)));
        var fields = Ui.Column(0,
            Ui.Overline("The energy drink index"),
            Ui.Text(Title, 22, FontWeight.SemiBold),
            nameRow,
            Ui.Label("Name in the app"),
            _name,
            _id.Margin(0, 4, 0, 0),
            Ui.Row(_sugarFree, _caffeineFree).Margin(0, 12, 0, 0),
            Ui.Row(Ui.Column(0, Ui.Label("Caffeine (mg)"), _caffeine), Ui.Column(0, Ui.Label("Can size (ml)"), _volume),
                Ui.Column(0, Ui.Label("Colour"), Ui.Row(_color, _swatch))),
            Ui.Muted("The colour is used when there's no photo, and for accents. It's picked from the photo automatically.", 12).Margin(0, 6, 0, 0),
            _error.Margin(0, 12, 0, 0));
        fields.Width = 420;
        fields.Margin = new Thickness(0, 0, 28, 0);

        var buttons = Ui.Row(Ui.Button("Cancel", () => Finish(false)), _save);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 18, 0, 0);
        Content = new Border { Padding = new Thickness(26, 22), Child = Ui.Column(0, Ui.Row(fields, photo), buttons) };

        _brand.TextChanged += (_, _) => NamePartsChanged();
        _flavor.TextChanged += (_, _) => NamePartsChanged();
        _name.TextChanged += (_, _) =>
        {
            if (!_settingName) _nameEdited = (_name.Text ?? "").Trim().Length > 0 && (_name.Text ?? "").Trim() != AutoName();
            UpdateId();
        };
        _color.TextChanged += (_, _) => { if (!_settingColor) _colorEdited = true; UpdateSwatch(); };
        _clean.IsCheckedChanged += (_, _) => ProcessImage();
        // ⌘V / Ctrl+V pastes an image when the clipboard has one (text boxes still paste text).
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.V && (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control))
                && FocusManager?.GetFocusedElement() is not TextBox)
                await PasteAsync();
        };

        if (existing == null)
        {
            SetColor("#888888");
            _removeImageButton.IsVisible = false;
            UpdateId();
            Opened += (_, _) => _brand.Focus();
        }
        else
        {
            _brand.Text = existing.Brand;
            _flavor.Text = existing.Flavor;
            SetName(existing.Name);
            _nameEdited = existing.Name != AutoName();
            _sugarFree.IsChecked = existing.SugarFree;
            _caffeineFree.IsChecked = existing.CaffeineFree;
            _caffeine.Text = existing.CaffeineMg > 0 ? existing.CaffeineMg.ToString() : "";
            _volume.Text = existing.VolumeMl > 0 ? existing.VolumeMl.ToString() : "";
            SetColor(existing.Color);
            _colorEdited = true; // keep the current colour unless a new photo is added
            _id.Text = $"ID: {existing.Id}";
            ShowExistingImage();
        }
    }

    // ---- name / id ---------------------------------------------------------------------------

    private string AutoName() => $"{(_brand.Text ?? "").Trim()} {(_flavor.Text ?? "").Trim()}".Trim();

    private void NamePartsChanged()
    {
        if (_nameEdited) return;
        SetName(AutoName());
    }

    private void SetName(string name)
    {
        _settingName = true;
        _name.Text = name;
        _settingName = false;
        UpdateId();
    }

    private void UpdateId()
    {
        if (_existing != null) return;
        var name = (_name.Text ?? "").Trim();
        _id.Text = name.Length == 0 ? "" : $"ID: {App.Store.NewDrinkId(name)}  ·  photo file: {App.Store.NewDrinkId(name)}.jpg";
    }

    // ---- colour ------------------------------------------------------------------------------

    private void SetColor(string hex)
    {
        _settingColor = true;
        _color.Text = hex;
        _settingColor = false;
        UpdateSwatch();
    }

    private void UpdateSwatch() => _swatch.Background = Ui.BrushOf(Store.NormalizeColor(_color.Text));

    // ---- photo -------------------------------------------------------------------------------

    private void ShowExistingImage()
    {
        if (_existing?.Image == null) { ShowPreview(null); _removeImageButton.IsVisible = false; return; }
        var path = Path.Combine(App.DataDir, _existing.Image.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) { ShowPreview(null); return; }
        try
        {
            ShowPreview(new MemoryStream(File.ReadAllBytes(path)));
            _imageInfo.Text = "Current photo. Drop, paste or choose a new one to replace it.";
        }
        catch { ShowPreview(null); }
    }

    private void ShowPreview(Stream? image)
    {
        (_preview.Source as IDisposable)?.Dispose();
        _preview.Source = image == null ? null : new Bitmap(image);
        _dropHint.IsVisible = image == null;
    }

    private void SetSource(byte[] bytes, string label)
    {
        _sourceBytes = bytes;
        _sourceLabel = label;
        _removeImage = false;
        ProcessImage();
    }

    private void ProcessImage()
    {
        if (_sourceBytes == null) return;
        _error.Text = "";
        try
        {
            _processed = ImageProcessor.Process(_sourceBytes, _clean.IsChecked == true);
            ShowPreview(new MemoryStream(_processed.Jpeg));
            _imageInfo.Text = $"{_sourceLabel} · {_processed.SourceWidth}×{_processed.SourceHeight} → JPG {_processed.Width}×{_processed.Height}, {_processed.Jpeg.Length / 1024} KB";
            if (!_colorEdited) SetColor(_processed.AccentColor);
            _removeImageButton.IsVisible = true;
        }
        catch (Exception e)
        {
            _processed = null;
            _sourceBytes = null;
            _error.Text = e.Message;
        }
    }

    private async Task ChooseFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a photo of the drink",
            FileTypeFilter =
            [
                new FilePickerFileType("Images") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.heic", "*.heif", "*.avif", "*.bmp", "*.gif", "*.tif", "*.tiff"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) LoadFile(path);
    }

    private void LoadFile(string path)
    {
        try { SetSource(File.ReadAllBytes(path), Path.GetFileName(path)); }
        catch (Exception e) { _error.Text = e.Message; }
    }

    private async Task PasteAsync()
    {
        if (Clipboard is not { } cb) return;
        var files = await cb.TryGetFilesAsync();
        if (files?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p != null) is { } path) { LoadFile(path); return; }
        using var bmp = await cb.TryGetBitmapAsync();
        if (bmp != null)
        {
            using var ms = new MemoryStream();
            bmp.Save(ms);
            SetSource(ms.ToArray(), "Pasted image");
            return;
        }
        _error.Text = "The clipboard has no image. Copy an image (right-click → Copy Image) and try again.";
    }

    /// <summary>Opens DrinkPhotos.html (shipped next to the program) in the browser.</summary>
    private void OpenPhotoGuide()
    {
        var guide = Path.Combine(AppContext.BaseDirectory, "DrinkPhotos.html");
        if (File.Exists(guide)) App.OpenFolder(guide); // `open` / Explorer also open a file in its default app
        else _error.Text = "The photo guide isn't installed.";
    }

    private void RemoveImage()
    {
        _sourceBytes = null;
        _processed = null;
        _removeImage = true;
        ShowPreview(null);
        _imageInfo.Text = "No photo — the app shows a coloured badge.";
        _removeImageButton.IsVisible = false;
    }

    // ---- save --------------------------------------------------------------------------------

    private async void Save()
    {
        _error.Text = "";
        var name = (_name.Text ?? "").Trim();
        if (name.Length == 0) { _error.Text = "Give the drink a name (brand and flavour)."; return; }
        if (!TryInt(_caffeine.Text, out var caffeine)) { _error.Text = "Caffeine must be a whole number of mg."; return; }
        if (!TryInt(_volume.Text, out var volume)) { _error.Text = "Can size must be a whole number of ml."; return; }
        if (_existing == null && App.Store.Drinks().Any(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            && !await Dialogs.Confirm(this, "Add drink", $"There's already a drink called “{name}”. Add another one anyway?"))
            return;
        var drink = new Drink
        {
            Id = _existing?.Id ?? App.Store.NewDrinkId(name),
            Name = name,
            Brand = (_brand.Text ?? "").Trim(),
            Flavor = (_flavor.Text ?? "").Trim(),
            SugarFree = _sugarFree.IsChecked == true,
            CaffeineFree = _caffeineFree.IsChecked == true,
            CaffeineMg = caffeine,
            VolumeMl = volume,
            Color = Store.NormalizeColor(_color.Text),
            Image = _removeImage ? null : _existing?.Image,
        };
        try
        {
            if (_removeImage && _existing?.Image != null)
            {
                var old = Path.Combine(App.DataDir, _existing.Image.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(old)) File.Delete(old);
            }
            App.Store.SaveDrink(drink, _processed?.Jpeg);
            Finish(true);
        }
        catch (Exception ex) { _error.Text = ex.Message; }
    }

    private static bool TryInt(string? s, out int value)
    {
        value = 0;
        s = (s ?? "").Trim();
        return s.Length == 0 || (int.TryParse(s, out value) && value >= 0);
    }
}
