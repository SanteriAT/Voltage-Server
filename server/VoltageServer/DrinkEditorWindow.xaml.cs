using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using VoltageServer.Data;
using VoltageServer.Imaging;

namespace VoltageServer;

/// <summary>Adds a new drink or edits an existing one, including its photo.</summary>
public partial class DrinkEditorWindow : Window
{
    private readonly Drink? _existing;
    private byte[]? _sourceBytes;      // the image as the user gave it
    private string _sourceLabel = "";
    private ImageProcessor.Result? _processed;
    private bool _removeImage;
    private bool _nameEdited;
    private bool _settingName;
    private bool _colorEdited;
    private bool _settingColor;

    public DrinkEditorWindow(Drink? existing)
    {
        InitializeComponent();
        _existing = existing;
        BrandBox.ItemsSource = App.Store.Brands();
        BrandBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => NameParts_Changed(null, null)));

        if (existing == null)
        {
            Title = "Add drink";
            SetColor("#888888");
            RemoveImageButton.Visibility = Visibility.Collapsed;
            UpdateId();
            Loaded += (_, _) => BrandBox.Focus();
        }
        else
        {
            Title = $"Edit {existing.Name}";
            SaveButton.Content = "Save changes";
            BrandBox.Text = existing.Brand;
            FlavorBox.Text = existing.Flavor;
            SetName(existing.Name);
            _nameEdited = existing.Name != AutoName();
            SugarFreeBox.IsChecked = existing.SugarFree;
            CaffeineFreeBox.IsChecked = existing.CaffeineFree;
            CaffeineBox.Text = existing.CaffeineMg > 0 ? existing.CaffeineMg.ToString() : "";
            VolumeBox.Text = existing.VolumeMl > 0 ? existing.VolumeMl.ToString() : "";
            SetColor(existing.Color);
            _colorEdited = true; // keep the current colour unless a new photo is added
            IdText.Text = $"ID: {existing.Id}";
            ShowExistingImage();
        }
    }

    // ---- name / id ---------------------------------------------------------------------------

    private string AutoName() => $"{BrandBox.Text.Trim()} {FlavorBox.Text.Trim()}".Trim();

    private void NameParts_Changed(object? sender, TextChangedEventArgs? e)
    {
        if (!IsInitialized || _nameEdited) return;
        SetName(AutoName());
    }

    private void SetName(string name)
    {
        _settingName = true;
        NameBox.Text = name;
        _settingName = false;
        UpdateId();
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingName) _nameEdited = NameBox.Text.Trim().Length > 0 && NameBox.Text.Trim() != AutoName();
        UpdateId();
    }

    private void UpdateId()
    {
        if (_existing != null || IdText == null) return;
        var name = NameBox.Text.Trim();
        IdText.Text = name.Length == 0 ? "" : $"ID: {App.Store.NewDrinkId(name)}  ·  photo file: {App.Store.NewDrinkId(name)}.jpg";
    }

    // ---- colour ------------------------------------------------------------------------------

    private void SetColor(string hex)
    {
        _settingColor = true;
        ColorBox.Text = hex;
        _settingColor = false;
        UpdateSwatch();
    }

    private void ColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingColor) _colorEdited = true;
        UpdateSwatch();
    }

    private void UpdateSwatch()
    {
        if (ColorSwatch == null) return;
        try { ColorSwatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Store.NormalizeColor(ColorBox.Text))); }
        catch { /* ignore half-typed values */ }
    }

    // ---- photo -------------------------------------------------------------------------------

    private void ShowExistingImage()
    {
        if (_existing?.Image == null) { ShowPreview(null); RemoveImageButton.Visibility = Visibility.Collapsed; return; }
        var path = Path.Combine(App.DataDir, _existing.Image.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) { ShowPreview(null); return; }
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bmp.UriSource = new Uri(path);
        bmp.EndInit();
        ShowPreview(bmp);
        ImageInfo.Text = "Current photo. Drop, paste or choose a new one to replace it.";
    }

    private void ShowPreview(ImageSource? img)
    {
        PreviewImage.Source = img;
        DropHint.Visibility = img == null ? Visibility.Visible : Visibility.Collapsed;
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
        ErrorText.Text = "";
        try
        {
            var src = ImageProcessor.Decode(_sourceBytes);
            _processed = ImageProcessor.Process(_sourceBytes, CleanBackground.IsChecked == true);
            ShowPreview(_processed.Preview);
            ImageInfo.Text = $"{_sourceLabel} · {src.PixelWidth}×{src.PixelHeight} → JPG {_processed.Preview.PixelWidth}×{_processed.Preview.PixelHeight}, {_processed.Jpeg.Length / 1024} KB";
            if (!_colorEdited) SetColor(_processed.AccentColor);
            RemoveImageButton.Visibility = Visibility.Visible;
        }
        catch (Exception e)
        {
            _processed = null;
            _sourceBytes = null;
            ErrorText.Text = e.Message;
        }
    }

    private void CleanBackground_Changed(object sender, RoutedEventArgs e) { if (IsInitialized) ProcessImage(); }

    private void ChooseFile_Click(object sender, RoutedEventArgs e) => ChooseFile();

    private void DropZone_Click(object sender, MouseButtonEventArgs e) => ChooseFile();

    private void ChooseFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a photo of the drink",
            Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.avif;*.heic;*.bmp;*.gif;*.tif;*.tiff|All files|*.*",
        };
        if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
    }

    private void LoadFile(string path)
    {
        try { SetSource(File.ReadAllBytes(path), Path.GetFileName(path)); }
        catch (Exception e) { ErrorText.Text = e.Message; }
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent("PNG") || e.Data.GetDataPresent(DataFormats.Bitmap);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropZone.BorderBrush = ok ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80));
        e.Handled = true;
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e) =>
        DropZone.BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80));

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropZone_DragLeave(sender, e);
        if (!TryLoadData(e.Data)) ErrorText.Text = "Couldn't read an image from that. Save it as a file and drop the file instead.";
    }

    private void PasteButton_Click(object sender, RoutedEventArgs e) => Paste();

    private void Paste_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        // Let text boxes paste text normally.
        if (Keyboard.FocusedElement is TextBox && !Clipboard.ContainsImage() && !Clipboard.ContainsFileDropList()) return;
        Paste();
    }

    private void Paste()
    {
        if (!TryLoadData(Clipboard.GetDataObject()))
            ErrorText.Text = "The clipboard has no image. Copy an image (right-click → Copy image) and try again.";
    }

    private bool TryLoadData(IDataObject? data)
    {
        if (data == null) return false;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            LoadFile(files[0]);
            return true;
        }
        // Browsers put a PNG (with transparency) on the clipboard; prefer it over the bitmap.
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png)
        {
            SetSource(png.ToArray(), "Pasted image");
            return true;
        }
        if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bmp)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            SetSource(ms.ToArray(), "Pasted image");
            return true;
        }
        return false;
    }

    /// <summary>Opens DrinkPhotos.html (installed next to the program) in the browser.</summary>
    private void PhotoGuide_Click(object sender, RoutedEventArgs e)
    {
        var guide = Path.Combine(AppContext.BaseDirectory, "DrinkPhotos.html");
        if (!File.Exists(guide)) { MessageBox.Show(this, "The photo guide isn't installed.", "Drink photo guide"); return; }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(guide) { UseShellExecute = true });
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        _sourceBytes = null;
        _processed = null;
        _removeImage = true;
        ShowPreview(null);
        ImageInfo.Text = "No photo — the app shows a coloured badge.";
        RemoveImageButton.Visibility = Visibility.Collapsed;
    }

    // ---- save --------------------------------------------------------------------------------

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { ErrorText.Text = "Give the drink a name (brand and flavour)."; return; }
        if (!TryInt(CaffeineBox.Text, out var caffeine)) { ErrorText.Text = "Caffeine must be a whole number of mg."; return; }
        if (!TryInt(VolumeBox.Text, out var volume)) { ErrorText.Text = "Can size must be a whole number of ml."; return; }
        if (_existing == null && App.Store.Drinks().Any(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            if (MessageBox.Show(this, $"There's already a drink called “{name}”. Add another one anyway?", "Add drink",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        }
        var drink = new Drink
        {
            Id = _existing?.Id ?? App.Store.NewDrinkId(name),
            Name = name,
            Brand = BrandBox.Text.Trim(),
            Flavor = FlavorBox.Text.Trim(),
            SugarFree = SugarFreeBox.IsChecked == true,
            CaffeineFree = CaffeineFreeBox.IsChecked == true,
            CaffeineMg = caffeine,
            VolumeMl = volume,
            Color = Store.NormalizeColor(ColorBox.Text),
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
            DialogResult = true;
        }
        catch (Exception ex) { ErrorText.Text = ex.Message; }
    }

    private static bool TryInt(string s, out int value)
    {
        value = 0;
        s = s.Trim();
        return s.Length == 0 || (int.TryParse(s, out value) && value >= 0);
    }
}
