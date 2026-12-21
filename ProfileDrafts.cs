// Keep unfinished form values for each selected profile. Capture raw input so changing rows does not
// discard an incomplete edit or force validation.

using System.Windows.Controls;

namespace AIControlPanel;

// Keep raw input (including unfinished ports) in memory until Save or Cancel.
internal sealed class ProfileDrafts(ComboBox kind, WrapPanel choices, params TextBox[] fields)
{
    private sealed record Draft(string Kind,string[] Values,bool[] Checks);
    private readonly Dictionary<string,Draft> _pending = new();
    private Draft? _baseline;
    private string? _key;
    // Take a snapshot of the form for later comparison.
    private Draft Capture() => new(kind.SelectedItem as string ?? "",
        fields.Select(f=>f.Text).ToArray(),choices.Children.Cast<CheckBox>().Select(c=>c.IsChecked==true).ToArray());

    private bool Changed(Draft current)=>_baseline!=null && (_baseline.Kind!=current.Kind
        || !_baseline.Values.SequenceEqual(current.Values) || !_baseline.Checks.SequenceEqual(current.Checks));

    public string? Hint => _key!=null && Changed(Capture()) ? "Есть несохранённые изменения" :
        _pending.Keys.Any(k=>k!=_key) ? "Есть черновики других профилей" : null;

    // Retain changed form values in memory under the current profile key.
    public void Remember()
    {
        if (_key==null || _baseline==null) return;
        var current=Capture();
        if (!Changed(current)) _pending.Remove(_key);
        else _pending[_key]=current;
    }

    // Restore the in-memory draft when returning to its profile.
    public bool Restore(string key)
    {
        _key=key;
        _baseline=Capture();
        if (!_pending.TryGetValue(key,out var draft)) return false;
        kind.SelectedItem=draft.Kind;
        for (int i=0;i<fields.Length;i++)
            if (!fields[i].IsReadOnly) fields[i].Text=draft.Values[i];
        for(int i=0;i<draft.Checks.Length;i++) ((CheckBox)choices.Children[i]).IsChecked=draft.Checks[i];
        return true;
    }

    // Clear saved draft for current profile key and reset tracking.
    public void Clear()
    {
        if (_key!=null) _pending.Remove(_key);
        _key=null;
    }

    public bool HasChanges { get { Remember(); return _pending.Count>0; } }
}
