using System.ComponentModel;
using System.Windows;

namespace OSCPReportWriter;

public enum NavKind { Cover, Chapter, Section, Machine, Group }

public class NavItem : INotifyPropertyChanged
{
    string _title = "";

    public required string Id { get; init; }
    public NavKind Kind { get; init; }

    /// <summary>Document key, for chapters and sections.</summary>
    public string? Key { get; init; }
    public string? Template { get; init; }

    public Chapter? Chapter { get; init; }        // chapter, or the chapter a section belongs to
    public SectionInfo? Section { get; init; }
    public Machine? Machine { get; init; }        // machine, or the machine a section belongs to
    public int Level { get; init; }

    public string Title
    {
        get => _title;
        set { _title = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
    }

    /// <summary>Has an editor (chapter text or section).</summary>
    public bool HasDocument => Kind is NavKind.Chapter or NavKind.Section;

    /// <summary>The list a section lives in (its chapter's or its machine's).</summary>
    public List<SectionInfo>? ParentSections => Kind == NavKind.Section ? (Chapter?.Sections ?? Machine?.Sections) : null;

    public Thickness Indent => new(Level * 14, Kind == NavKind.Group ? 12 : 0, 0, Kind == NavKind.Group ? 2 : 0);
    public FontWeight Weight => Kind is NavKind.Machine or NavKind.Cover or NavKind.Chapter ? FontWeights.SemiBold : FontWeights.Normal;
    public double TextSize => Kind == NavKind.Group ? 10.5 : 13;
    public double TextOpacity => Kind == NavKind.Group ? 0.55 : 1.0;
    public bool Selectable => Kind != NavKind.Group;

    public static string MachineTitle(Machine m) =>
        string.IsNullOrWhiteSpace(m.Ip) ? m.Name : $"{m.Name}  ({m.Ip})";

    public event PropertyChangedEventHandler? PropertyChanged;
}
