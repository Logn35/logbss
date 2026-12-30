using HiveCalc.Core;
using static HiveCalc.App.Ui;
using System.Text.Json;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private sealed record Preview(double Fraction, string Reason = "")
    {
        public string Change => Reason.Length != 0 ? Reason : double.IsNaN(Fraction) ? "" : Delta(Fraction,"%");
    }
    private readonly Dictionary<ComboBox, Dictionary<string, Preview>> previews = [];
    private readonly CheckBox bestGear = Check("Sort by honey");
    private CancellationTokenSource? choicesPending;
    private bool choicesBusy;

    private void SetupChoices()
    {
        foreach(var box in gearBoxes.Values.Concat([mutation,beequip]))
        {
            previews[box]=[];
            box.DrawMode=DrawMode.OwnerDrawFixed;
            box.ItemHeight=Font.Height+4;
            box.DropDown += (_,_) => box.DropDownWidth = Math.Max(box.DropDownWidth,this.Px(495));
            box.DrawItem += (_,e) =>
            {
                e.DrawBackground();
                if (e.Index < 0 || e.Index >= box.Items.Count || box.Items[e.Index] is not Option item) return;
                var p=previews[box].GetValueOrDefault(item.Id);
                string value = item.Id==Unreleased ? "" : p?.Change ?? "…";
                var color = p?.Reason.Length>0 ? SystemColors.GrayText : e.ForeColor;
                var r=e.Bounds;
                if (!e.State.HasFlag(DrawItemState.ComboBoxEdit))
                {
                    int width=Math.Min(r.Width/2,TextRenderer.MeasureText(value,box.Font).Width+8);
                    TextRenderer.DrawText(e.Graphics,value,box.Font,new Rectangle(r.Right-width,r.Top,width,r.Height),color,
                        TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.Right|TextFormatFlags.NoPrefix);
                    r.Width-=width;
                }
                TextRenderer.DrawText(e.Graphics,item.Name,box.Font,r,color,TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
                e.DrawFocusRectangle();
            };
            box.DropDownClosed += (_,_) => BeginInvoke(()=>SortChoices(box));
        }
        bestGear.CheckedChanged += (_,_) => { foreach(var b in gearBoxes.Values) SortChoices(b); };
        scenarioHelp.SetToolTip(bestGear, "Sorts gear by honey instead of name.");
        FormClosed += (_,_)=>choicesPending?.Cancel();
    }

    private void SortChoices(ComboBox box)
    {
        if (IsDisposed || box.IsDisposed || box.DroppedDown || !previews.TryGetValue(box,out var map) || map.Count==0) return;
        bool order = gearBoxes.ContainsValue(box) ? bestGear.Checked : beeOrder.SelectedIndex==2;
        var options = box.Items.Cast<Option>().OrderBy(o=>o.Id==Unreleased).ThenBy(o=>map.GetValueOrDefault(o.Id)?.Reason.Length>0)
            .ThenByDescending(o=>order ? map.GetValueOrDefault(o.Id)?.Fraction : null)
            .ThenBy(o=>o.Id==""?0:o.Id.StartsWith('@')?1:2)
            .ThenBy(o=>o.Id==""?"":o.Name).ToArray();
        var id = box.SelectedIndex<0 ? null : box.Id();
        Sync(()=>box.Options(options,id,null));
    }

    private string? InvalidItem(HiveLayout h, int[] indices, BeequipChoice? item)
    {
        if (item==null) return null;
        if(item.OwnedId!=null && (indices.Length>1 || OwnedBeequip.Worn(h,myItems).Any(p=>
            !indices.Contains(p.Key) && p.Value.Item.OwnedId==item.OwnedId))) return "Equipped on another bee";
        if (!Data.Beequips.TryGetValue(item.Id,out var def)) return "Not recognized by this version";
        var worn=h.Slots.Take(h.SlotCount).Where((s,i)=>!indices.Contains(i) && s.Beequip!=null).ToArray();
        if (worn.Length+indices.Length>h.BeequipLimit) return "All beequip slots are in use";
        if (def.Limit is int max && worn.Count(s=>s.Beequip!.Id==item.Id)+indices.Length>max) return $"Limit of {max} already reached";
        foreach(int i in indices)
        {
            var s=h.Slots[i];
            if(s.Bee==null) return "Select a bee first";
            if(!Data.Bees.TryGetValue(s.Bee,out var wearer)) return "Unknown bee";
            var reason=def.Requires.Unmet(wearer,s,Data).FirstOrDefault();
            if(reason!=null) return "Requires "+reason;
        }
        return null;
    }
    /// <summary>Honey with every bee in the selected slots, or with each choice of the lists in view. Runs beside the window.</summary>
    private async void QueueChoices()
    {
        if (IsDisposed || !IsHandleCreated || current.Length==0 || previews.Count==0) return;
        choicesPending?.Cancel();
        choicesPending?.Dispose();
        choicesPending=new();
        var cancel=choicesPending.Token;
        int tab=tabs.SelectedIndex;
        int[] selected=[.. Selection];
        choicesBusy=tab is BeesTab or GearTab;
        if(!choicesBusy) return;
        var layout=LayoutStore.Clone(doc);
        var occupied=selected.Where(i=>layout.Slots[i].Bee!=null).ToArray();
        var boxes = tab == BeesTab ? [mutation,beequip] : gearBoxes.Values.ToArray();
        var options=boxes.ToDictionary(b=>b,b=>b.Items.Cast<Option>().Select(o=>o.Id).Where(id=>id!=Unreleased).ToArray());
        var gearIds=gearBoxes.ToDictionary(p=>p.Value,p=>p.Key);
        foreach(var b in boxes) previews[b].Clear();
        if(tab==BeesTab) { beeChoices.Clear(); beeList.Invalidate(); }
        try
        {
            await Task.Delay(120,cancel);
            double before = await Task.Run(()=>HoneyAnalysis.Honey(layout,Data),cancel);
            Preview Score(HiveLayout h) => new(before<=0 ? double.NaN : HoneyAnalysis.Honey(h,Data)/before-1);
            // One processor stays free for the window.
            Task<Dictionary<string,Preview>> All(IEnumerable<string> ids, Func<string,Preview> one) => Task.Run(()=>ids.AsParallel()
                .WithDegreeOfParallelism(Math.Max(1,Environment.ProcessorCount-1)).WithCancellation(cancel).Select(id=>(id,Value:Behind(()=>one(id)))).ToDictionary(x=>x.id,x=>x.Value),cancel);
            if(tab==BeesTab)
            {
                bool gift=placeGifted.Checked;
                int rank=(int)placeLevel.Value;
                var found=await All(Data.Bees.Keys, id=>
                {
                    if(BeeReason(layout,selected,id) is string why) return new(0,why);
                    var other=LayoutStore.Clone(layout);
                    HiveEdits.Place(other,Data,selected,id,gift,rank);
                    return Score(other);
                });
                if(cancel.IsCancellationRequested || IsDisposed) return;
                foreach(var (id,p) in found) beeChoices[id]=p;
                FilterBees();
            }
            foreach(var b in boxes)
            {
                if(tab==BeesTab && occupied.Length==0) continue;
                var map=await All(options[b], id=>
                {
                    var other=LayoutStore.Clone(layout);
                    string? why=null;
                    if(b==mutation) HiveEdits.Mutate(other,Data,occupied,id.Length==0?null:id);
                    else if(b==beequip)
                    {
                        var item=SelectedItem(id);
                        why=InvalidItem(other,occupied,item);
                        foreach(int i in occupied) other.Slots[i].Beequip=item;
                    }
                    else SetGear(other,gearIds[b],id);
                    return why==null?Score(other):new(0,why);
                });
                if(cancel.IsCancellationRequested || IsDisposed) return;
                previews[b]=map;
                SortChoices(b);
                b.Invalidate();
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { if (!IsDisposed && !cancel.IsCancellationRequested) status.Text="Could not calculate the honey changes. "+ex.GetBaseException().Message; }
        finally { if(!cancel.IsCancellationRequested) choicesBusy=false; }
    }
}
