namespace DocxToMd;

public sealed class SearchSuggestion(int index, string label)
{
    public int Index { get; } = index;
    public string Label { get; } = label;
}
