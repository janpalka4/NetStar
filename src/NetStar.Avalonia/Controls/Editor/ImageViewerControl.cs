using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using NetStar.Core.Editor;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Clean, theme-aware image viewer displayed inside the editor area when an image file is opened.
/// Loads bytes into memory so the file on disk is never locked.
/// </summary>
public sealed class ImageViewerControl : UserControl
{
    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _infoText = new()
    {
        Classes = { "muted" },
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _zoomText = new()
    {
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center,
        MinWidth = 44,
        TextAlignment = TextAlignment.Center
    };
    private readonly TextBlock _errorText = new()
    {
        FontSize = 12,
        IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(24)
    };
    private readonly ScrollViewer _scroller;

    private Bitmap? _bitmap;
    private double _zoom = 1.0;
    private bool _fitToWindow = true;
    private string? _loadedPath;

    public ImageViewerControl()
    {
        var zoomOutBtn = new Button { Content = "−", Classes = { "ghost" }, FontSize = 13, Padding = new Thickness(8, 2), Height = 26 };
        var zoomInBtn = new Button { Content = "+", Classes = { "ghost" }, FontSize = 13, Padding = new Thickness(8, 2), Height = 26 };
        var actualBtn = new Button { Content = "100%", Classes = { "ghost" }, FontSize = 11.5, Padding = new Thickness(8, 2), Height = 26 };
        var fitBtn = new Button { Content = "Fit", Classes = { "secondary" }, FontSize = 11.5, Padding = new Thickness(8, 2), Height = 26 };

        zoomOutBtn.Click += (_, _) => SetZoom(Math.Max(0.1, _zoom * 0.8));
        zoomInBtn.Click += (_, _) => SetZoom(Math.Min(10.0, _zoom * 1.25));
        actualBtn.Click += (_, _) => SetZoom(1.0);
        fitBtn.Click += (_, _) =>
        {
            _fitToWindow = true;
            ApplyZoom();
        };

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { zoomOutBtn, _zoomText, zoomInBtn, actualBtn, fitBtn }
        };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(controls, Dock.Right);
        headerDock.Children.Add(controls);
        headerDock.Children.Add(_infoText);

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 6),
            Child = headerDock
        };
        header.Bind(Border.BackgroundProperty, header.GetResourceObservable("Theme.Card"));
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));
        _errorText.Bind(TextBlock.ForegroundProperty, _errorText.GetResourceObservable("Token.Diagnostic.Error"));

        var host = new Grid
        {
            Children = { _image, _errorText }
        };
        host.Bind(BackgroundProperty, host.GetResourceObservable("Editor.Background"));

        _scroller = new ScrollViewer
        {
            Content = host,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _scroller.Bind(BackgroundProperty, _scroller.GetResourceObservable("Editor.Background"));

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(_scroller, 1);
        root.Children.Add(header);
        root.Children.Add(_scroller);
        Content = root;
    }

    public void LoadFile(string filePath)
    {
        if (string.Equals(_loadedPath, filePath, StringComparison.OrdinalIgnoreCase) && _bitmap is not null)
        {
            return;
        }

        _loadedPath = filePath;
        _bitmap?.Dispose();
        _bitmap = null;
        _image.Source = null;
        _errorText.IsVisible = false;

        try
        {
            var bytes = File.ReadAllBytes(filePath);
            using var ms = new MemoryStream(bytes, writable: false);
            _bitmap = new Bitmap(ms);
            _image.Source = _bitmap;
            _infoText.Text = $"{Path.GetFileName(filePath)}   ·   {_bitmap.PixelSize.Width} × {_bitmap.PixelSize.Height} px   ·   {FileViewerClassifier.FormatFileSize(bytes.LongLength)}";
            _fitToWindow = true;
            _zoom = 1.0;
            ApplyZoom();
        }
        catch (Exception ex)
        {
            _infoText.Text = Path.GetFileName(filePath);
            _errorText.Text = $"Could not decode image: {ex.Message}";
            _errorText.IsVisible = true;
        }
    }

    private void SetZoom(double newZoom)
    {
        _fitToWindow = false;
        _zoom = newZoom;
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        if (_bitmap is null)
        {
            _zoomText.Text = "—";
            return;
        }

        if (_fitToWindow)
        {
            _image.Width = double.NaN;
            _image.Height = double.NaN;
            _image.Stretch = Stretch.Uniform;
            _zoomText.Text = "Fit";
        }
        else
        {
            _image.Stretch = Stretch.Fill;
            _image.Width = Math.Max(1, _bitmap.PixelSize.Width * _zoom);
            _image.Height = Math.Max(1, _bitmap.PixelSize.Height * _zoom);
            _zoomText.Text = $"{Math.Round(_zoom * 100)}%";
        }
    }
}
