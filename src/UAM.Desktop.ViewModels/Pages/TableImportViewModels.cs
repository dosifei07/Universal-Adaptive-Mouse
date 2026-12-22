using UAM.Application;
using UAM.Desktop.Shared.Mvvm;

namespace UAM.Desktop.ViewModels;

/// <summary>One selectable source column (or "not mapped") in a mapping row.</summary>
public sealed record TableColumnChoice(int? Index, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// One canonical field and the source column the user mapped to it. Changing
/// the selection calls back into the page, which rebuilds the preview.
/// </summary>
public sealed class TableFieldMappingViewModel : ObservableObject
{
    private readonly Action _changed;
    private TableColumnChoice _selectedChoice;

    public TableFieldMappingViewModel(
        TrainingTableField field,
        IReadOnlyList<TableColumnChoice> choices,
        int? guessedColumn,
        Action changed)
    {
        Field = field;
        Label = TrainingTableSchema.LabelOf(field);
        IsRequired = TrainingTableSchema.Get(field).Required;
        Choices = choices;
        _changed = changed;
        _selectedChoice = choices.FirstOrDefault(x => x.Index == guessedColumn) ?? choices[0];
    }

    public TrainingTableField Field { get; }

    public string Label { get; }

    public bool IsRequired { get; }

    public string RequirementText => IsRequired ? "Required" : "Optional";

    public string AutomationName => $"Map the {Label} field";

    public IReadOnlyList<TableColumnChoice> Choices { get; }

    public TableColumnChoice SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            if (value is not null && SetProperty(ref _selectedChoice, value))
            {
                _changed();
            }
        }
    }

    public int? ColumnIndex => _selectedChoice.Index;
}

/// <summary>One row of the import preview as shown on the page.</summary>
public sealed class TablePreviewRowViewModel
{
    public TablePreviewRowViewModel(TablePreviewRow row)
    {
        LineNumber = row.LineNumber;
        LineText = $"Row {row.LineNumber}";
        Summary = row.Summary;
        StateText = row.IsValid ? "Ready" : "Skipped";
        ErrorsText = string.Join(" ", row.Errors);
        IsValid = row.IsValid;
    }

    public int LineNumber { get; }

    public string LineText { get; }

    public string Summary { get; }

    public string StateText { get; }

    public string ErrorsText { get; }

    public bool IsValid { get; }
}
