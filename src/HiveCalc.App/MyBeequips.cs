using HiveCalc.Core;
using static HiveCalc.App.Ui;
using System.Text.Json;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private static string CaseFile => Program.Files.Beequips;
    private List<OwnedBeequip> myItems = [];
    private string? caseError;
    private void ReadCase()
    {
        try
        {
            myItems=OwnedBeequip.Load(CaseFile,Data);
        }
        catch(Exception ex) { caseError=ex.Message; }
    }
    private static string ItemKey(OwnedBeequip item) => "@"+item.Item.OwnedId;
    private BeequipChoice? SelectedItem(string id)
    {
        if (id.StartsWith('@')) return myItems.FirstOrDefault(x=>ItemKey(x)==id)?.Item;
        return Data.Beequips.TryGetValue(id,out var def) ? BeequipBudget.Average(def) : null;
    }
    private string ItemType() => SelectedItem(beequip.Id())?.Id ?? "";
    private static string Estimate(string roll) => roll=="Real" ? "actual stats" : "assumed "+roll.ToLowerInvariant()+" stats";
    private void ItemOptions()
    {
        var worn=OwnedBeequip.Worn(doc,myItems);
        string? id=Shared(Selection.Where(i=>doc.Slots[i].Bee!=null).Select(i=>
            worn.TryGetValue(i,out var entry)?ItemKey(entry):doc.Slots[i].Beequip?.Id));
        var options=myItems.Select((item,i)=>new Option(ItemKey(item),
            $"Owned: {ItemName(item.Item.Id)} ({Estimate(item.Roll)})"));
        beequip.Options(options.Concat(Data.Beequips.Values.Where(x=>unreleased.Checked || x.Released)
            .OrderBy(x=>x.Name).Select(x=>new Option(x.Id,x.Id==id ? x.Name : x.Name+" (not owned, average stats)")))
            .Append(new Option(Unreleased,unreleased.Checked ? "Hide unreleased beequips" : "Show unreleased beequips")),id);
    }

    private void MyBeequips()
    {
        if(caseError!=null) { MessageBox.Show(this,caseError, "Could not read My beequips"); return; }
        CommitEdits();
        using var dialog=Dialog("My beequips",960,590);
        var items=Clone(myItems);
        var worn=OwnedBeequip.Worn(doc,items).ToDictionary(p=>ItemKey(p.Value),p=>p.Key);
        var list=new ReportList(("Beequip",145),("Stats",165),("Equipped on",130));
        var rollsGrid=Grid("Stat","+Value","Minimum","Maximum");
        rollsGrid.Columns[0].FillWeight=210;
        rollsGrid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
        rollsGrid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        var type=Combo();
        type.Options(Data.Beequips.Values.Where(d=>unreleased.Checked || d.Released).OrderBy(d=>d.Name).Select(d=>new Option(d.Id,d.Name)),null,null);
        type.SelectedIndex=0;
        var quality=Combo();
        quality.Options([new("Low","Low"),new("Average","Average"),new("Good roll","Good roll"),new("Real","Actual")], null, null);
        var potential=Combo();
        potential.Options(Enumerable.Range(0,11).Select(n=>new Option(n.ToString(),$"{n/2d:0.#} stars")),"","Unknown");
        var info=Label("");
        var countLabel=Label("");
        var title=Label("Select a beequip");
        string? selected=null;
        bool loading=false;
        OwnedBeequip? Entry()=>items.Find(x=>ItemKey(x)==selected);
        void Rows()
        {
            countLabel.Text=items.Count==0 ? "No beequips yet. Choose one under New beequip and click Add, then enter its actual values on the right." :
                $"{items.Count} beequip{(items.Count==1 ? "" : "s")}, {items.Count(i=>i.Roll!="Real")} with assumed stats. Enter the actual values on the right.";
            list.Rows(items.Select((x,i)=>new ReportRow(ItemKey(x),[$"{i+1}. {ItemName(x.Item.Id)}",Estimate(x.Roll),
                worn.TryGetValue(ItemKey(x),out int slot)?$"{engine.BeeName(doc.Slots[slot].Bee!).Replace(" Bee","")}, slot {slot+1}":"Not equipped"])),true);
        }
        void Editor()
        {
            loading=true;
            try
            {
                rollsGrid.Rows.Clear();
                var entry=Entry();
                potential.Enabled=quality.Enabled=entry!=null;
                if(entry==null) {title.Text="Select a beequip";info.Text="";return;}
                var q=entry.Item;
                if (!Data.Beequips.TryGetValue(q.Id,out var def))
                {
                    potential.Enabled=quality.Enabled=false;
                    title.Text=ItemName(q.Id);
                    info.Text="This version does not recognize this beequip. It stays in your list but has no effect.";
                    return;
                }
                title.Text=def.Name;
                Choose(quality,entry.Roll);
                Choose(potential,(q.Potential*2)?.ToString()??"");
                foreach(var stat in def.Stats)
                {
                    var (lo,hi)=RollBounds(stat);
                    int r=rollsGrid.Rows.Add(stat.Stat+(stat.Target=="hive"?" (hive)":""),
                        q.Values.TryGetValue(stat.Key,out double value)?Amount(value,stat.Op):"",Amount(lo,stat.Op),Amount(hi,stat.Op));
                    rollsGrid.Rows[r].Tag=stat;
                }
                info.Text=BeequipBudget.Calculate(q,def).Problems.FirstOrDefault() ?? "Leave a value blank if your beequip does not have that stat.";
            }
            finally { loading=false; }
        }
        list.SelectedIndexChanged+=(_,_)=>{
            if(list.Updating || list.Selection==null) return;
            selected=list.Selection; Editor();
        };
        void SelectCopy(OwnedBeequip? item)
        {
            Rows();
            if(item!=null && list.Items[ItemKey(item)] is {} row)
            {
                row.Selected=row.Focused=true; row.EnsureVisible(); selected=row.Name;
            }
            else selected=null;
            Editor();
        }
        void Modify(string mode, Action<BeequipChoice> action)
        {
            if(loading || Entry() is not {} entry) return;
            action(entry.Item);
            items[items.IndexOf(entry)]=entry with {Roll=mode};
            Rows();
            info.Text=BeequipBudget.Calculate(entry.Item,Data.Beequips[entry.Item.Id]).Problems.FirstOrDefault() ??
                "Leave a value blank if your beequip does not have that stat.";
        }
        quality.SelectionChangeCommitted+=(_,_)=>{
            string roll=quality.Id();
            Modify(roll,q=>{ if(roll!="Real") q.Values=BeequipBudget.Preset(Data.Beequips[q.Id],roll).Values; });
            Editor();
        };
        potential.SelectionChangeCommitted+=(_,_)=>Modify(quality.Id(),q=>q.Potential=int.TryParse(potential.Id(),out int n)?n/2d:null);
        rollsGrid.CellValueChanged+=(_,e)=>{
            if(loading || e.ColumnIndex!=1 || e.RowIndex<0 || rollsGrid.Rows[e.RowIndex].Tag is not BeequipStat stat) return;
            var v=rollsGrid[1,e.RowIndex].Value;
            Modify("Real",q=>{
                if(string.IsNullOrWhiteSpace(v?.ToString())) q.Values.Remove(stat.Key);
                else if(Parse(v,out var n)) q.Values[stat.Key]=n/Scale(stat.Op);
            });
            Choose(quality,"Real");
        };
        rollsGrid.CellValidating+=(_,e)=>{
            if(!loading && e.ColumnIndex==1 && !string.IsNullOrWhiteSpace(e.FormattedValue?.ToString()) && !Parse(e.FormattedValue,out double _))
            { info.Text="Enter a number or clear the cell.";e.Cancel=true; }
        };
        var add=Button("Add",()=>{
            var copy=OwnedBeequip.New(Data.Beequips[type.Id()]);
            items.Add(copy); SelectCopy(copy);
        });
        var remove=Button("Remove",()=>{
            if(Entry() is not {} entry) return;
            items.Remove(entry); SelectCopy(items.FirstOrDefault());
        });
        var cancel=Button("Cancel",()=>dialog.DialogResult=DialogResult.Cancel);
        cancel.CausesValidation=false;
        var save=Button("Save",()=>{
            rollsGrid.EndEdit();
            try {OwnedBeequip.Save(CaseFile,items,Data);}
            catch(Exception ex){MessageBox.Show(dialog,ex.Message,"Could not save My beequips");return;}
            dialog.DialogResult=DialogResult.OK;
        });
        dialog.CancelButton=cancel;
        var content=Table([48,52],[100]);
        content.Controls.Add(Stack((countLabel,0),(list.WholeRows(),100),(Fields(("New beequip",type)),0),(Flow(add,remove),0)),0,0);
        content.Controls.Add(Stack((title,0),(Fields(("Stats",quality),("Stars",potential)),0),(rollsGrid,100),(info,0)),1,0);
        dialog.Controls.Add(Stack((content,100),(Flow(save,cancel),0)));
        dialog.Shown+=(_,_)=>SelectCopy(items.FirstOrDefault());
        if (ShowTool(dialog)!=DialogResult.OK) return;
        var previously=OwnedBeequip.Worn(doc,myItems);
        myItems=items;
        Change(()=>{
            foreach(var (slot,old) in previously)
            {
                var updated=items.FirstOrDefault(i=>ItemKey(i)==ItemKey(old));
                if(JsonSerializer.Serialize(updated)!=JsonSerializer.Serialize(old))
                    doc.Slots[slot].Beequip=updated==null ? null : Clone(updated.Item);
            }
        });
        Sync(RefreshBee);
        QueueChoices();
    }
}
