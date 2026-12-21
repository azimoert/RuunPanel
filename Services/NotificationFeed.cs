// Session-only notices keep routing IDs, never prompts, file paths or raw server responses.
namespace AIControlPanel.Services;

internal enum NoticeRoute { Operation, Gallery, Inspection, Updates, Setup, Queue }
internal sealed record PanelNotice(Guid Id,string Title,string State,NoticeRoute Route,bool Problem,DateTime Time)
{
    public Guid? Target {get;init;}
    public bool Read {get;set;}
    public string Stamp=>Time.ToLocalTime().ToString("dd.MM · HH:mm:ss");
    // Map notice route to localized action label for user interface display.
    public string Action=>Route switch {
        NoticeRoute.Gallery=>"Результат", NoticeRoute.Inspection=>"Диагностика",
        NoticeRoute.Updates=>"Обновления",NoticeRoute.Setup=>"Настройки",NoticeRoute.Queue=>"Очередь",
        _=>Problem?"Причина":"Подробности"};
    public string Toggle=>Read?"В новые":"Прочитано";
}

internal sealed class NotificationFeed
{
    private readonly List<PanelNotice> rows=[];
    public int Unread=>rows.Count(x=>!x.Read);
    public int Total=>rows.Count;
    // Add new notice to feed and maintain maximum size by removing oldest entries.
    public void Add(PanelNotice item)
    {
        if(rows.Any(n=>n.Id==item.Id)) return;
        rows.Insert(0,item);
        if(rows.Count>100) rows.RemoveAt(rows.Count-1);
    }
    // Add completed operation notice with state and route based on success or pause.
    public void Complete(Operation op,bool paused)
    {
        var problem=op.State is not ("Готово" or "Отменено");
        Add(new(op.LocalId,op.Title,op.State+(paused?" · очередь на паузе":""),
            op.File!=null && !problem?NoticeRoute.Gallery:NoticeRoute.Operation,problem || paused,op.Finished??DateTime.UtcNow));
    }
    public PanelNotice[] Filter(int mode,string query)=>rows.Where(n=>
        (mode switch {1=>!n.Read,2=>n.Problem,3=>n.Route==NoticeRoute.Gallery,_=>true}) &&
        UiLanguage.Matches($"{n.Title} {n.State} {n.Action}",query.Trim())).ToArray();
    // Mark the current feed as read.
    public void MarkAll() { foreach(var item in rows) item.Read=true; }
    // Remove acknowledged entries from the feed.
    public void ClearRead()=>rows.RemoveAll(item=>item.Read);
}
