namespace DocxToMd.Core;

/// <summary>Literal search over the current Markdown text, using UTF-16 offsets.</summary>
public sealed class MarkdownSearch
{
    private readonly List<int> _matches = [];
    private string _text = "";

    public string Query { get; private set; } = "";
    public IReadOnlyList<int> Matches => _matches;
    public int CurrentIndex { get; private set; } = -1;

    public void ReplaceText(string text)
    {
        _text = text;
        SetQuery("");
    }

    public void UpdateText(string text)
    {
        _text = text;
        Refresh();
    }

    public void SetQuery(string query)
    {
        Query = query;
        Refresh();
    }

    public int Move(int direction)
    {
        if (_matches.Count == 0) return -1;
        CurrentIndex = CurrentIndex < 0
            ? (direction < 0 ? _matches.Count - 1 : 0)
            : (CurrentIndex + (direction < 0 ? -1 : 1) + _matches.Count) % _matches.Count;
        return _matches[CurrentIndex];
    }

    public int Choose(int index)
    {
        if ((uint)index >= (uint)_matches.Count) return -1;
        CurrentIndex = index;
        return _matches[index];
    }

    public string Describe(int index)
    {
        var position = _matches[index];
        var line = 1;
        for (var i = 0; i < position; i++)
            if (_text[i] == '\n' || (_text[i] == '\r' && (i + 1 == _text.Length || _text[i + 1] != '\n'))) line++;
        var start = position;
        while (start > 0 && _text[start - 1] != '\r' && _text[start - 1] != '\n') start--;
        var end = position;
        while (end < _text.Length && _text[end] != '\r' && _text[end] != '\n') end++;
        var snippetStart = Math.Max(start, position - 30);
        var snippetEnd = Math.Min(end, Math.Max(position + Query.Length, snippetStart + 80));
        snippetEnd = Math.Min(snippetEnd, snippetStart + 120);
        return $"Line {line}: {(snippetStart > start ? "…" : "")}{_text[snippetStart..snippetEnd]}{(snippetEnd < end ? "…" : "")}";
    }

    private void Refresh()
    {
        _matches.Clear();
        CurrentIndex = -1;
        if (Query.Length == 0) return;
        for (var start = 0; start <= _text.Length - Query.Length;)
        {
            var match = _text.IndexOf(Query, start, StringComparison.OrdinalIgnoreCase);
            if (match < 0) break;
            _matches.Add(match);
            start = match + 1;
        }
    }
}
