using System;
using System.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

public sealed partial class ClassicDivingGear
{
    internal static bool FreeKey(Keys key)
    {
        var cfg=GameSettings.CurrentConfig;
        foreach(var binding in cfg.KeyMap.Bindings)
            if(binding.Value.Key==key)return false;
        foreach(var binding in cfg.InventoryKeyMap.Bindings)
            if(binding.Key==key)return false;
        return true;
    }
    private static bool WorldInput(Character c) => Screen.Selected==GameMain.GameScreen &&
        !GUI.PauseMenuOpen && GUI.KeyboardDispatcher.Subscriber==null && GUI.MouseOn==null &&
        !Inventory.IsMouseOnInventory && Inventory.DraggingItems.Count==0 && c.CanInteract &&
        !c.IsRagdolled && c.SelectedItem==null && c.SelectedSecondaryItem==null;

    internal static ClassicDivingGear? LocalLine(Character c)
    {
        if(Attached(c) is {} mine)return mine;
        if(RopeWorld.Lines.Count==0 || !CableEnd.On(c).Sample(out var self))return null;
        var cursor=FarseerPhysics.ConvertUnits.ToSimUnits(GameMain.GameScreen.Cam.ScreenToWorld(PlayerInput.MousePosition));
        ClassicDivingGear? selected=null;
        float best=.50f*.50f;
        foreach(var active in RopeWorld.Lines)
        {
            if(active.Gear is not {} g || g.Winder!=null || g.First is Character || g.Second is Character)continue;
            Check(g.First as Item,g);Check(g.Second as Item,g);
        }
        void Check(Item? it,ClassicDivingGear g)
        {
            if(it==null || !Mounted(it))return;
            var point=Metres(it);
            var d=Vector2.DistanceSquared(point,cursor);
            if(d>=best || Vector2.DistanceSquared(point,self.End.Point)>2.0f*2.0f ||
               !c.CanInteractWith(it))return;
            selected=g;best=d;
        }
        return selected;
    }

    internal static bool CanWheel(Character c) => PlayerInput.KeyDown(Keys.L) && FreeKey(Keys.L) &&
        WorldInput(c) && RopeWorld.Active && LocalLine(c) is {Winder:null,Link:not null} &&
        !c.HeldItems.Any(x=>x.Prefab.Identifier==Reel) &&
        !GameSettings.CurrentConfig.KeyMap.Bindings.Any(kv=>kv.Key is not (InputType.ScrollUp or InputType.ScrollDown)
            && kv.Value.MouseButton is MouseButton.MouseWheelDown or MouseButton.MouseWheelUp);

    internal static void HandInput(Character c,float dt)
    {
        if(!WorldInput(c) || PlayerInput.KeyHit(Keys.J))return;
        var g=LocalLine(c);
        bool quick=PlayerInput.KeyDown(Keys.Y) && FreeKey(Keys.Y);
        var reel=c.HeldItems.FirstOrDefault(x=>x.Prefab.Identifier==Reel);
        if(reel!=null){
            if(quick && !c.IsKeyDown(InputType.Use) && g is {Link:{} connection,Winder:null} &&
               g.Second==c && reel.Condition>0)TurnReel(g,connection,true,dt);
            return;
        }
        if(quick && PlayerInput.KeyHit(Keys.Y) && !c.IsKeyDown(InputType.Use))
        {
            foreach(var x in c.HeldItems)
            {
                if(x.Condition<=0 || x.GetComponent<ClassicDivingGear>() is not {Kind:Safety or Hose or Utility or Tow} held)continue;
                if(Timing.TotalTimeUnpaused-held.lastUse<.2 || !CableEnd.On(c).Sample(out var self))return;
                var target=held.Pointed(c,self.End.Point);
                if(target==null || held.Link!=null && target==held.First){held.Notice("target");return;}
                held.lastUse=Timing.TotalTimeUnpaused;
                held.Clip(c,true);return;
            }
        }
        if(g==null || g.Winder!=null || g.Link==null || c.IsKeyDown(InputType.Use))return;
        int wheel=PlayerInput.ScrollWheelSpeed;
        if(wheel!=0 && CanWheel(c)){g.ByHand(wheel<0,.20f);return;}
        bool shorten=PlayerInput.KeyDown(Keys.OemOpenBrackets) && FreeKey(Keys.OemOpenBrackets);
        bool pay=PlayerInput.KeyDown(Keys.OemCloseBrackets) && FreeKey(Keys.OemCloseBrackets);
        if(shorten!=pay)g.ByHand(pay,Math.Clamp(dt,.001f,.04f));
    }
}

// Reserve only a real wheel event in the active game. Never change PlayerInput
// state, other cameras, key mappings or the player's zoom target.
[HarmonyPatch(typeof(Camera),nameof(Camera.MoveCamera),typeof(float),typeof(bool),typeof(bool),typeof(bool),typeof(bool?))]
internal static class CableWheel
{
    private static void Prefix(Camera __instance,ref bool __2)
    {
        if(__2 && PlayerInput.ScrollWheelSpeed!=0 && __instance==GameMain.GameScreen?.Cam &&
           Character.Controlled is {} c && ClassicDivingGear.CanWheel(c))__2=false;
    }
}
