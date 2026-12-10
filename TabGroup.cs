using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace LightWeb;

/// <summary>Gruppo di schede: nome, colore e se è chiuso (si vede solo l'etichetta).</summary>
public sealed class TabGroup : INotifyPropertyChanged
{
    /// <summary>Gli stessi colori dei gruppi di Chrome, nomi in italiano.</summary>
    public static readonly (string Id, string Name, string Hex)[] Colors =
    {
        ("blue", "Blu", "#8AB4F8"), ("red", "Rosso", "#F28B82"), ("grey", "Grigio", "#A8ADB4"),
        ("yellow", "Giallo", "#FDD663"), ("green", "Verde", "#81C995"), ("pink", "Rosa", "#FF8BCB"),
        ("purple", "Viola", "#C58AF9"), ("cyan", "Azzurro", "#78D9EC"), ("orange", "Arancione", "#FCAD70"),
    };

    public static Brush BrushOf(string id)
    {
        var hex = Colors.FirstOrDefault(c => c.Id == id).Hex ?? Colors[0].Hex;
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    string _name = "";
    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value?.Trim() ?? "")) Changed(nameof(HasName)); }
    }
    public bool HasName => _name.Length > 0;

    string _color = "blue";
    public string Color
    {
        get => _color;
        set { if (Set(ref _color, value)) Changed(nameof(Brush)); }
    }
    public Brush Brush => BrushOf(_color);

    bool _collapsed;
    public bool Collapsed { get => _collapsed; set => Set(ref _collapsed, value); }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name!);
        return true;
    }
}

/// <summary>Gruppo salvato con la sessione: le schede da <see cref="Start"/> per <see cref="Count"/> in LastSession.</summary>
public sealed class SavedTabGroup
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "blue";
    public bool Collapsed { get; set; }
    public int Start { get; set; }
    public int Count { get; set; }
}
