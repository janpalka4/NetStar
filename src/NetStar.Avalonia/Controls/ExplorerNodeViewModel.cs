using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

public sealed class ExplorerNodeViewModel : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _childrenLoaded;
    private bool _isLoading;

    public ExplorerNode Model { get; }
    public string Name => Model.Name;
    public string FullPath => Model.FullPath;
    public bool IsDirectory => Model.IsDirectory;
    public bool HasChildren => Model.HasChildren;
    public ObservableCollection<ExplorerNodeViewModel> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IconGeometry));
            OnPropertyChanged(nameof(IconBrush));
        }
    }

    public bool ChildrenLoaded
    {
        get => _childrenLoaded;
        set => _childrenLoaded = value;
    }

    public bool IsLoading
    {
        get => _isLoading;
        set => _isLoading = value;
    }

    public string EffectiveIconKey =>
        Model.IsDirectory && _isExpanded ? "folderOpen" : Model.IconKey;

    public Geometry? IconGeometry =>
        ResolveResource<Geometry>($"Icon.{NormalizeKey(EffectiveIconKey)}")
        ?? ResolveResource<Geometry>(Model.IsDirectory ? "Icon.Folder" : "Icon.File");

    public IBrush? IconBrush =>
        ResolveResource<IBrush>($"Token.Icon.{NormalizeKey(EffectiveIconKey)}")
        ?? ResolveResource<IBrush>(Model.IsDirectory ? "Token.Icon.Folder" : "Token.Icon.File")
        ?? ResolveResource<IBrush>("Theme.MutedForeground");

    public event PropertyChangedEventHandler? PropertyChanged;

    public ExplorerNodeViewModel(ExplorerNode model)
    {
        Model = model;
        if (model.HasChildren)
        {
            // Placeholder pro zobrazení šipky před lazy načtením.
            Children.Add(CreatePlaceholder());
        }
    }

    public bool IsPlaceholder => string.IsNullOrEmpty(Model.FullPath);

    public void RefreshThemeResources()
    {
        OnPropertyChanged(nameof(IconGeometry));
        OnPropertyChanged(nameof(IconBrush));
        foreach (var child in Children)
        {
            child.RefreshThemeResources();
        }
    }

    private static ExplorerNodeViewModel CreatePlaceholder() =>
        new(new ExplorerNode(string.Empty, "Načítání...", string.Empty, false, "file", false), isPlaceholder: true);

    private ExplorerNodeViewModel(ExplorerNode model, bool isPlaceholder)
    {
        _ = isPlaceholder;
        Model = model;
    }

    private static T? ResolveResource<T>(string key) where T : class
    {
        if (Application.Current is null)
        {
            return null;
        }

        return Application.Current.Resources.TryGetResource(key, Application.Current.ActualThemeVariant, out var value)
            ? value as T
            : null;
    }

    private static string NormalizeKey(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return key;
        }

        var parts = key.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
            {
                parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
            }
        }

        return string.Join('.', parts);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
