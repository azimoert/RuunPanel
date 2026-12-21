// Connect workflow model slots to the local catalog. Selections belong to the profile draft until the user
// saves them.

using System.Windows;
using System.Windows.Controls;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class GenerationPage
{
    private const string All="@all";
    private const string Extra="@adapter";
    private GenerationSelection selection=new();
    private GenerationAsset[] assets=[];
    private string expected="",assetRoot="",scanNotice="";
    private int scanVersion;
    private ModelSlot? Slot=>Slots.SelectedItem as ModelSlot;

    // Reset asset UI state by incrementing a version and clearing all asset-related data and selections.
    private void ResetAssets()
    {
        scanVersion++;
        AssetPanel.IsExpanded=false;
        Slots.ItemsSource=null;
        AssetRows.ItemsSource=null;
        SearchAsset.Text="";
        assets=[];
    }

    private void ExpandAssets(object sender,RoutedEventArgs e)=>LoadAssets();
    private void RefreshAssets(object sender,RoutedEventArgs e)=>LoadAssets();

    // Load and display assets from the model directory, updating UI elements and handling errors with version
    // checks.
    private async void LoadAssets()
    {
        using var progressScope=Banner.Begin("Читаю каталог моделей…");
        var version=++scanVersion;
        var key=Slot?.Key;
        Slots.ItemsSource=null;
        AssetRows.ItemsSource=null;
        UseAsset.IsEnabled=false;
        SelectionInfo.Text="";
        Compatibility.Text=AssetCount.Text="";
        try
        {
            assetRoot=HostConfiguration.ComfyRoot;
            var root=assetRoot;
            var graph=GenerationPlan.Read(Workflow.Text.Trim(),root,"","").Graph;
            expected=GenerationModels.Expected(graph);
            var slots=GenerationModels.Slots(graph);
            slots.Add(new(Extra,"lora_name","Дополнительная LoRA · только MODEL","Без LoRA"));
            slots.Add(new(All,"","Весь каталог · просмотр",""));
            var result=await Task.Run(()=>GenerationModels.Scan(root));
            if(version!=scanVersion) return;
            assets=result.Items;
            scanNotice=string.Join(" · ",result.Issues.Take(2));
            Slots.ItemsSource=slots;
            Slots.SelectedItem=slots.FirstOrDefault(s=>s.Key==key) ?? slots.First();
        }
        catch(Exception ex) { if(version==scanVersion) SelectionInfo.Text=Banner.Error(ex.Message); }
    }

    // Adjust UI visibility and strength value based on the selected slot type and update the asset search.
    private void SlotChanged(object s,SelectionChangedEventArgs e)
    {
        if(Slot is not {} slot) return;
        StrengthRow.Visibility=slot.Key==Extra ? Visibility.Visible : Visibility.Collapsed;
        Strength.Value=selection.Strength;
        SearchAsset.Text="";
        ListAssets();
    }

    // Trigger asset listing update whenever the search text changes.
    private void SearchChanged(object s,TextChangedEventArgs e)
    {
        if(AssetRows!=null) ListAssets();
    }

    // Update UI with selected asset details, filter options, and enable/disable controls based on slot type.
    private void ListAssets()
    {
        if(Slot is not {} slot) return;
        var chosen=slot.Key==Extra ? selection.Adapter : selection.Replacements.GetValueOrDefault(slot.Key);
        SelectionInfo.Text="Выбор · "+(chosen ?? slot.Original)+(slot.Key==Extra && chosen!=null ? $" · {selection.Strength:0.00}" : "");
        var all=slot.Key==All;
        ClearSlot.IsEnabled=!all;
        if(all) SelectionInfo.Text="Для замены выберите вход workflow в списке выше.";
        var category=GenerationModels.Category(slot.Field);
        var matches=assets.Where(m=>(all || m.Category==category) &&
            m.Name.Contains(SearchAsset.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToList();
        var folders=all ? "все папки" : "models/"+string.Join(", ",GenerationPlan.Folders[category]);
        AssetCount.Text=$"Найдено · {matches.Count} из {assets.Length} файлов · {folders} "+scanNotice;
        AssetRows.ItemsSource=matches;
        AssetRows.SelectedItem=matches.FirstOrDefault(m=>m.Name==(chosen ?? slot.Original)) ?? matches.FirstOrDefault();
        if(AssetRows.SelectedItem!=null) AssetRows.ScrollIntoView(AssetRows.SelectedItem);
        if(AssetRows.SelectedItem==null)
        {
            UseAsset.IsEnabled=false;
            Compatibility.Text="Нет файлов Safetensors для этого входа. Проверьте папку и фильтр.";
        }
    }

    // Check asset compatibility and update UI with a preview message without executing the model.
    private void PreviewAsset(object s,SelectionChangedEventArgs e)
    {
        UseAsset.IsEnabled=false;
        if(Slot is not {} slot || AssetRows.SelectedItem is not GenerationAsset asset) return;
        try
        {
            Compatibility.Text=GenerationModels.Check(assetRoot,asset.Category,asset.Name,expected,slot.Original)
                +" · предварительная проверка, без запуска.";
            UseAsset.IsEnabled=slot.Key!=All;
        }
        catch(Exception ex) { Compatibility.Text=Banner.Error(ex.Message); }
    }

    // Apply selected asset to the generation plan, update the draft, and handle errors during plan building.
    private void ChooseAsset(object s,RoutedEventArgs e)
    {
        if(Slot is not {} slot || AssetRows.SelectedItem is not GenerationAsset asset || !UseAsset.IsEnabled) return;
        if(assetRoot!=HostConfiguration.ComfyRoot) { LoadAssets(); return; }
        var next=selection with { Replacements=new(selection.Replacements) };
        if(slot.Key==Extra) next=next with { Adapter=asset.Name,Strength=Math.Round(Strength.Value,2) };
        else if(asset.Name==slot.Original) next.Replacements.Remove(slot.Key);
        else next.Replacements[slot.Key]=asset.Name;
        try
        {
            _=GenerationPlan.Build(Workflow.Text.Trim(),assetRoot,"","",next);
            ApplyDraft(next);
        }
        catch(Exception ex) { Compatibility.Text=Banner.Error(ex.Message); }
    }

    // Clear the selected asset from the draft and reset related parameters based on the slot type.
    private void ClearAsset(object s,RoutedEventArgs e)
    {
        if(s!=ClearSlot) { ApplyDraft(new()); return; }
        if(Slot is not {} slot) return;
        var next=selection with {Replacements=new(selection.Replacements)};
        if(slot.Key==Extra) next=next with {Adapter=null,Strength=0.8};
        else next.Replacements.Remove(slot.Key);
        ApplyDraft(next);
    }

    // Update the draft with new selection data, mark changes, and refresh the UI and generation plan.
    private void ApplyDraft(GenerationSelection next)
    {
        selection=next;
        HasChanges=true;
        Strength.Value=next.Strength;
        ProfileNotice.Text="Черновик · нажмите «Сохранить и выбрать» для применения.";
        ListAssets();
        ShowPlan();
    }
}
