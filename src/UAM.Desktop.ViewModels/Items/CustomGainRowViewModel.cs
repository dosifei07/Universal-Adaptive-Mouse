using UAM.Desktop.Shared.Mvvm;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// One proposed gain shown beside the optional override the user may type. The
/// recommendation's value stays visible next to the editor, so customising a
/// profile never hides the measured recommendation the user is deviating from.
/// </summary>
public sealed class CustomGainRowViewModel : ObservableObject
{
    public CustomGainRowViewModel(string label, string? arrow, double recommended)
    {
        Label = label;
        Arrow = arrow;
        Recommended = recommended;

        var row = new GainRowViewModel(label, arrow, recommended);
        RecommendedText = row.GainText;
        RecommendedDeltaText = row.DeltaText;

        Editor = new EditableGainViewModel(label, arrow, recommended);
    }

    public string Label { get; }

    public string? Arrow { get; }

    /// <summary>The recommended gain, untouched by any edit.</summary>
    public double Recommended { get; }

    public string RecommendedText { get; }

    public string RecommendedDeltaText { get; }

    public EditableGainViewModel Editor { get; }

    public bool HasChanged => Editor.HasChanged;

    public bool IsValid => Editor.IsValid;
}
