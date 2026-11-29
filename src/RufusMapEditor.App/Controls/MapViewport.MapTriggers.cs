using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace RufusMapEditor.App.Controls;
public partial class MapViewport
{
    private bool TryMapTriggerMenu(MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Right||_vm is null)return false;
        var cell=HitCell(e.GetPosition(this));if(cell is not int id||!_vm.MapTriggerSuns().Contains(id))return false;
        var menu=new ContextMenu();var item=new MenuItem{Header="Conectar trigger..."};
        item.Click+=(_,_)=>_vm.OpenMapTriggers(id);menu.Items.Add(item);menu.PlacementTarget=this;menu.IsOpen=true;e.Handled=true;return true;
    }
}
