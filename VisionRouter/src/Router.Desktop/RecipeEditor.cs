using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Router.Core;

namespace Router.Desktop;

public partial class MainWindow
{
    private Recipe _draft = RecipeStore.Demo();
    private bool _changed, _teachingU, _loadingDraft;
    private readonly List<(Recipe Snapshot, int Index)> _undo = [];
    private bool ParametersChanged()=> RecipeName.Text!=_draft.Name || Diameter.Text!=Value(_draft.ToolDiameter) ||
        Feed.Text!=Value(_draft.Feed) || CutZ.Text!=Value(-_draft.CutZ) || SafeZ.Text!=Value(_draft.ClearanceZ)
        || ToolPicker.SelectedIndex!=(int)_draft.Tool;
    private void Remember()
    {
        if (_undo.Count>=40) _undo.RemoveAt(0);
        _undo.Add((_draft,PathGrid.SelectedIndex));
        UndoBtn.IsEnabled=true;
    }
    private void UndoClick(object sender,RoutedEventArgs e)
    {
        if(Board.Teaching)
        {
            if(Board.TeachSecond!=null){Board.TeachSecond=null;Hint("重新点选开口第二端。");}
            else if(Board.TeachStart!=null){Board.TeachStart=null;Hint("重新点选起点。");}
            else { CancelTeach();Hint("采点已取消。"); }
            Board.InvalidateVisual();return;
        }
        if(ParametersChanged()){LoadFields(_draft);Hint("已还原上次预检的参数。");return;}
        if(_undo.Count==0)return;
        var (recipe,selected)=_undo[^1];_undo.RemoveAt(_undo.Count-1);
        LoadFields(recipe);PreviewDraft(recipe,selected);
        _changed=true;
        UndoBtn.IsEnabled=_undo.Count>0;
        Hint("已撤销上一步。可继续修改或预演草稿。");
    }
    private static string Value(double n)=>n.ToString("G",CultureInfo.InvariantCulture);
    private bool IsDirty()=>_changed||ParametersChanged();
    private void Hint(string value,bool error=false)
    {
        EditorHint.Text=value; EditorHint.ToolTip=value;
        EditorHint.Foreground=ColorOf(error?"#B42318":"#075F50");
    }
    private void SetDraft(Recipe input)
    {
        _teachingReference=null;
        _changed=false;
        _draft=RecipeStore.Clone(input);
        _undo.Clear();
        CancelTeach();
        LoadFields(_draft);
        PreviewDraft(_draft);
    }
    private void LoadFields(Recipe input)
    {
        _loadingDraft=true;
        try
        {
            RecipeName.Text=input.Name; Diameter.Text=Value(input.ToolDiameter);Feed.Text=Value(input.Feed);
            CutZ.Text=Value(-input.CutZ); SafeZ.Text=Value(input.ClearanceZ);
            ToolPicker.SelectedIndex=(int)input.Tool;
        }
        finally { _loadingDraft=false; }
        DescribeTool();
    }
    private void ToolChanged(object sender,SelectionChangedEventArgs e)=>DescribeTool();
    private void ParameterChanged(object sender,TextChangedEventArgs e)=>DescribeTool();
    private void DescribeTool()
    {
        if(_loadingDraft||!_editing||ToolNote==null)return;
        UndoBtn.IsEnabled=Board.Teaching || _undo.Count>0 || ParametersChanged();
        try
        {
            var r=WithFields();
            string type = r.Tool==ToolProfile.Flat?"平底刀":$"半圆刃 R {r.ToolDiameter/2:0.###}";
            ToolNote.Text=$"板面 0   ·   净空 +{r.ClearanceZ:0.###}   ·   切削 {r.CutZ:0.###} mm\n{type}    理想槽宽 {UShapeGeometry.SurfaceWidth(r):0.###} mm";
            ToolNote.Foreground=ColorOf("#174C8C");
        }
        catch(Exception ex){ToolNote.Text=ex.Message;ToolNote.Foreground=ColorOf("#B42318");}
        ToolNote.ToolTip=ToolNote.Text;
        if(!Board.Teaching&&ParametersChanged()) Hint("参数已修改。请检查刀路与禁区，再预演。");
    }
    private Recipe WithFields()=>_draft with
    {
        Name=RecipeName.Text.Trim(),ToolDiameter=NumberPad.DiameterField.Read(Diameter),Feed=NumberPad.FeedField.Read(Feed),
        CutZ=-NumberPad.DepthField.Read(CutZ),ClearanceZ=NumberPad.LiftField.Read(SafeZ),Tool=(ToolProfile)ToolPicker.SelectedIndex
    };
    private void PreviewDraft(Recipe candidate,int selected=-1,bool remember=false)
    {
        var plan=ToolpathEditor.Preflight(candidate);
        if(remember){Remember();_changed=true;}
        _draft=candidate;
        if(remember)LoadFields(candidate);
        Board.Display(plan,null);
        SetHeader(candidate);
        PathGrid.ItemsSource=candidate.Features.Select((f,i)=>new
        {
            f.Id,Kind=f.Kind==GeometryKind.Line?"直线":f.Kind==GeometryKind.UShape?"连续 U 形":f.Clockwise?"顺时针弧":"逆时针弧",
            From=$"{f.From.X:0.##}  /  {f.From.Y:0.##}",To=$"{f.To.X:0.##}  /  {f.To.Y:0.##}",
            Side=f.Side switch{OffsetSide.KeepLeft=>"左侧保留",OffsetSide.KeepRight=>"右侧保留",_=>"刀心线"},
            Length=$"{plan.Blocks[i].Length:0.##} mm"
        }).ToArray();
        PathGrid.SelectedIndex=selected;
        if(selected>=0)
        {
            PathGrid.UpdateLayout();
            PathGrid.ScrollIntoView(PathGrid.SelectedItem);
        }
        RefreshSelection();
        DescribeTool();
        Hint($"预检通过   ·   {plan.Blocks.Length} 个切削块   ·   总长 {plan.Blocks.Sum(x=>x.Length):0.##} mm\n刀路与矩形禁区、轴行程无冲突。");
    }
    private void PathSelected(object sender,SelectionChangedEventArgs e)
    {
        Board.Selected=PathGrid.SelectedIndex;
        Board.InvalidateVisual();
        if(DeleteBtn!=null && ReverseBtn!=null)RefreshSelection();
    }
    private void RefreshSelection()
    {
        int index=PathGrid.SelectedIndex;
        bool active=!Board.Teaching&&index>=0&&index<_draft.Features.Length;
        OnlyBtn.IsEnabled=DeleteBtn.IsEnabled=active&&_draft.Features.Length>1;
        ReverseBtn.IsEnabled=active;
        UpBtn.IsEnabled=active&&index>0;
        DownBtn.IsEnabled=active&&index+1<_draft.Features.Length;
    }
    private void SegmentClick(object sender,RoutedEventArgs e)
    {
        int index=PathGrid.SelectedIndex;
        if(Board.Teaching||index<0)return;
        try
        {
            var r=WithFields();
            var list=r.Features.ToArray();
            if(sender==OnlyBtn)
            {
                if(!Program.Testing&&MessageBox.Show(this,$"仅保留 {list[index].Id} 这一段？其他段将从草稿移除，可撤销。","仅留此段",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                list=[list[index]];index=0;
            }
            else if(sender==ReverseBtn)
            {
                var item=list[index];
                list[index]=item with { From=item.To,To=item.From, Clockwise=item.Kind==GeometryKind.Arc&&!item.Clockwise,
                    Side=item.Side switch { OffsetSide.KeepLeft=>OffsetSide.KeepRight,OffsetSide.KeepRight=>OffsetSide.KeepLeft,_=>OffsetSide.Center } };
            }
            else
            {
                int dest=index+(sender==UpBtn?-1:1);if(dest<0||dest>=list.Length)return;
                (list[dest],list[index])=(list[index],list[dest]);index=dest;
            }
            PreviewDraft(r with{Features=list},index,true);
        }
        catch(Exception ex){Hint(ex.Message,true);}
    }
    private void CancelTeach()
    {
        Board.Teaching=false;Board.TeachStart=null;Board.TeachSecond=null;_teachingU=false;
        TeachBtn.Content="直线示教";UTeachBtn.Content="∪  U 形示教";
        TeachBtn.IsEnabled=UTeachBtn.IsEnabled=true;
        UndoBtn.IsEnabled=_undo.Count>0 || (_editing && ParametersChanged());
        RefreshSelection();
        Board.InvalidateVisual();
    }
    private void TeachClick(object sender,RoutedEventArgs e)
    {
        if(Board.Teaching){CancelTeach();Hint("已取消本次采点。");return;}
        _teachingU=sender==UTeachBtn;
        Board.Teaching=true;
        (_teachingU?UTeachBtn:TeachBtn).Content="取消采点";
        (_teachingU?TeachBtn:UTeachBtn).IsEnabled=false;
        UndoBtn.IsEnabled=true;RefreshSelection();
        Hint(_teachingU?"1 / 3   点开口第一端，作为下刀点。":"1 / 2   在板面点选直线起点。");
    }
    internal void PickPoint(XY point)
    {
        if(!_editing)
        {
            if(_tab!=RunTab||!EditTab.IsEnabled||Board.Hit(point)<0)return;
            Navigate(EditTab);
        }
        if(!Board.Teaching)
        {
            PathGrid.SelectedIndex=Board.Hit(point);
            if(PathGrid.SelectedIndex>=0)PathGrid.ScrollIntoView(PathGrid.SelectedItem);
            return;
        }
        if(Board.TeachStart is not XY start)
        {
            Board.TeachStart=point;
            Hint(_teachingU?"2 / 3   点选开口另一端，作为退刀点。":$"2 / 2   起点 ({point.X:0.##}, {point.Y:0.##}) mm   ·   点选终点。");
            Board.InvalidateVisual();
            return;
        }
        try
        {
            if(_teachingU && Board.TeachSecond==null)
            {
                if(point==start){Hint("开口两端不能重合。请重选第二点。",true);return;}
                Board.TeachSecond=point;
                Hint("3 / 3   点选 U 形底部，槽深须大于开口半宽。");
                Board.InvalidateVisual();return;
            }
            string prefix=_teachingU?"U":"T";
            int n=_draft.Features.Length+1;
            while(_draft.Features.Any(f=>string.Equals(f.Id,$"{prefix}{n:00}",StringComparison.OrdinalIgnoreCase)))n++;
            var line=_teachingU?UShapeGeometry.Create($"{prefix}{n:00}",start,Board.TeachSecond!.Value,point):new Feature($"{prefix}{n:00}",start,point);
            PreviewDraft(WithFields() with {Features=[.._draft.Features,line]},_draft.Features.Length,true);
            CancelTeach();
            Hint($"已追加 {line.Id}。默认仿真全部 {_draft.Features.Length} 段。只需此段可点「仅留此段」。");
        }
        catch(Exception ex){ Hint(ex.Message+" 可重选或撤销。",true); }
    }
    private void DeleteClick(object sender,RoutedEventArgs e)
    {
        int index=PathGrid.SelectedIndex;
        if(index<0||_draft.Features.Length<=1)return;
        try
        {
            CancelTeach();
            PreviewDraft(WithFields() with{Features=_draft.Features.Where((_,i)=>i!=index).ToArray()},-1,true);
            _changed=true;
        }
        catch(Exception ex){Hint(ex.Message,true);}
    }
    private Recipe SnapshotDraft()
    {
        if(Board.Teaching)throw new InvalidOperationException("请先完成或取消当前采点。");
        var input=WithFields();
        int minimum=string.Equals(input.Name,_current.Name,StringComparison.OrdinalIgnoreCase)
            ? checked(Math.Max(_current.Revision,input.Revision)+1) : input.Revision;
        return input with { Revision=_production.NextRevision(input.Name,minimum), PanelIndex=0 };
    }
    private void ApplyClick(object sender,RoutedEventArgs e)
    {
        if(_lost||_state?.Phase!=Phase.Ready)return;
        try
        {
            var input=SnapshotDraft();
            var preview=RouterModules.Milling().Preview(Registration.ForPanel(input,_panelIndex));
            _production.Archive(input);
            RecipeStore.Save(_activeFile,input);
            _shownFrames=-1;
            _rejection=null;
            ClearReview();_current=input;_preview=preview;
            SetDraft(input);ShowActivity();Navigate(RunTab);
        }
        catch(Exception ex){Hint("未保存。"+ex.Message,true);}
    }
    private void ValidateClick(object sender,RoutedEventArgs e)
    {
        try
        {
            if(Board.Teaching)throw new InvalidOperationException("请完成或取消当前采点。");
            PreviewDraft(WithFields(),PathGrid.SelectedIndex,ParametersChanged());
        }
        catch(Exception ex){Hint("预检未通过。"+ex.Message,true);}
    }
    internal MenuItem Example(string title,string sampleId)
    {
        var item=new MenuItem{Header=title,Height=48,Tag=sampleId};
        item.Click+=FileClick;
        return item;
    }
    private void FileClick(object sender,RoutedEventArgs e)
    {
        try
        {
            if(sender==DemoBtn)
            {
                var menu=new ContextMenu{PlacementTarget=DemoBtn,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
                    FontSize=15,MinWidth=260};
                foreach(var (title,sampleId) in new[]{("连续 U 形与槽刀   ·   U-03","U-03"),
                    ("四拼连接筋   ·   PANEL-04","PANEL-04"),("圆弧与禁区   ·   ARC-02","ARC-02")})
                {
                    menu.Items.Add(Example(title,sampleId));
                }
                menu.IsOpen=true;return;
            }
            const string filter="分板配方 (*.json)|*.json";
            if(sender==ExportBtn)
            {
                var input=SnapshotDraft();
                RecipeStore.Validate(input);
                var d=new SaveFileDialog{FileName="recipe-r"+input.Revision+".json",Filter=filter};
                if(d.ShowDialog(this)==true)
                {
                    if(string.Equals(Path.GetFullPath(d.FileName),_activeFile,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("请另选导出位置，不能覆盖当前工作配方。");
                    RecipeStore.Save(d.FileName,input);Hint("已导出配方，尚未改变工作台。");
                }
                return;
            }
            if((IsDirty()||Board.Teaching)&&MessageBox.Show(this,"用新草稿替换尚未保存的更改或采点？","配方示教",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            Recipe recipe;
            if(sender==ImportBtn)
            {
                var d=new OpenFileDialog{Filter=filter,InitialDirectory=Path.Combine(AppContext.BaseDirectory,"samples")};
                if(d.ShowDialog(this)!=true)return;
                recipe=RecipeStore.Load(d.FileName);
            }
            else if(sender is MenuItem {Tag:string id} && id is "U-03" or "PANEL-04" or "ARC-02")
                recipe=RecipeStore.Load(Path.Combine(AppContext.BaseDirectory,"samples",id+".json"));
            else return;
            LoadDraft(recipe);
        }
        catch(Exception ex){Hint(ex.Message,true);}
    }
    internal void LoadDraft(Recipe recipe)
    {
        SetDraft(recipe);
        Board.Zoom(0);
        _changed=true;
    }
}
