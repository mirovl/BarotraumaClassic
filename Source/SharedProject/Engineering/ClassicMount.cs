using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;
using FarseerPhysics;

namespace BarotraumaLegacyRestoration.Engineering;

public sealed class ClassicMount : Holdable, IClientSerializable
{
    public ClassicMount(Item item, ContentXElement element) : base(item, element) { }

    internal bool IsHullTool => Item.Prefab.Identifier.Value is "classicoredrill" or "classicdiscsaw";

    internal bool Accepts(Vector2 world, Character user)
    {
        if (Item.Prefab.Identifier=="classicdiscsaw") return false; // Saved attached heads still load through native Holdable.Load.
        if (!float.IsFinite(world.X) || !float.IsFinite(world.Y) || user == null) return false;
        int w = Math.Max(4, Item.Rect.Width), h = Math.Max(4, Item.Rect.Height);
        // MapEntity rectangles use a top coordinate and extend down towards smaller world Y.
        var area = new Rectangle((int)world.X-w/2, -(int)world.Y-h/2, w, h);
        static Rectangle ScreenOrder(Rectangle r) => new(r.X,-r.Y,r.Width,r.Height);
        Hull hull = Hull.FindHull(world);
        Structure? backing = hull == null ? EngineeringHullMount.Backing(world,this) : null;
        Submarine? sub = hull?.Submarine ?? backing?.Submarine;
        if (sub == null || sub.TeamID != user.TeamID ||
            !(sub.Info.IsPlayer || (sub.Info.IsOutpost && OwnedPort(sub)))) return false;
        bool drill = IsHullTool;
        if (drill && (hull != null || backing == null || !backing.HasBody || backing.IsPlatform)) return false;
        if (hull == null && ((!drill && Item.Prefab.Identifier != "classiccamera" && Item.Prefab.Identifier != "classiccurrentmeter" && Item.Prefab.Identifier != "classicdiveanchor" && Item.Prefab.Identifier!="classictoweye" && Item.GetComponent<PhysicsFoundation.Ropes.ClassicWinch>()==null) || backing == null)) return false;
        if (hull != null && !ScreenOrder(hull.WorldRect).Contains(area)) return false;
        foreach (var other in Item.ItemList)
        {
            if (other == Item || other.Submarine != sub || other.ParentInventory != null ||
                !area.Intersects(ScreenOrder(other.WorldRect))) continue;
            if (other.body?.Enabled == true && other.GetComponent<Holdable>()?.Attached == false) continue;
            if (other.GetComponent<Door>() != null || other.GetComponent<Ladder>() != null ||
                other.GetComponent<DockingPort>() != null || other.GetComponent<ClassicMount>()?.Attached == true ||
                other.GetComponent<Repairable>() != null) return false;
        }
        foreach (var gap in Gap.GapList)
            if (gap.Submarine == sub && area.Intersects(ScreenOrder(gap.WorldRect))) return false;
        foreach (var wall in Structure.WallList)
            if (wall.Submarine == sub && wall.HasBody && wall != backing &&
                area.Intersects(ScreenOrder(wall.WorldRect))) return false;
        return true;
    }
    private static readonly Lazy<ContentPackage.Dependency> Harbor = new(() =>
        new ContentPackage.Dependency(ContentPackageManager.VanillaCorePackage ?? throw new InvalidOperationException("Vanilla package is not loaded."),
            new System.Xml.Linq.XElement("Dependency",
                new System.Xml.Linq.XAttribute("identifier","classic_owned_harbor"),
                new System.Xml.Linq.XAttribute("SteamAppIds","3714450"),
                new System.Xml.Linq.XAttribute("isoptional",true))));
    private static bool OwnedPort(Submarine port)
    {
        var level=Level.Loaded;
        if(level==null || ContentPackageManager.VanillaCorePackage==null || GameMain.GameSession?.Campaign==null)return false;
        Location? location=port==level.StartOutpost?level.StartLocation:port==level.EndOutpost?level.EndLocation:null;
        if(location==null || !ContentPackageManager.EnabledPackages.Regular.Any(Harbor.Value.Matches))return false;
#if CLIENT
        const string assembly="HomeAndHarborClient";
#else
        const string assembly="HomeAndHarborServer";
#endif
        // Ask the active DLC for its read-only ownership list. It owns the campaign data and its lifetime.
        var loaded=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name==assembly);
        var query=loaded?.GetType("HomeAndHarbor.PersistentOutpostData")?.GetMethod("GetOwnedLocations",BindingFlags.Public|BindingFlags.Static,null,Type.EmptyTypes,null);
        if(query?.ReturnType!=typeof(IEnumerable<Location>))return false;
        try{return ((IEnumerable<Location>)query.Invoke(null,null)!).Contains(location);}
        catch(TargetInvocationException){return false;}
    }
#if SERVER
    void IClientSerializable.ServerEventRead(IReadMessage msg, Client c)
    {
        // Inspect the native packet position, leaving the full vanilla reader and its checks in control.
        int position = msg.BitPosition;
        if (msg.LengthBits-position<97) return;
        Vector2 sim = new(msg.ReadSingle(),msg.ReadSingle());
        msg.ReadSingle();msg.ReadBoolean();
        if (c.Character == null || Item.ParentInventory!=c.Character.Inventory || !Item.CanClientAccess(c) ||
            !Accepts(ConvertUnits.ToDisplayUnits(sim)+(c.Character.Submarine?.Position??Vector2.Zero),c.Character)) return;
        msg.BitPosition = position;
        base.ServerEventRead(msg,c);
    }
#endif
}

[HarmonyPatch]
internal static class EngineeringPlacementPreview
{
    private static readonly MethodInfo? Position = AccessTools.Method(typeof(Holdable),"GetAttachPosition",new[]{typeof(Character),typeof(bool)});
    private static MethodBase? TargetMethod() => AccessTools.Method(typeof(Holdable),"CanBeAttached",
        new[]{typeof(Character),typeof(IEnumerable<Item>).MakeByRefType(),typeof(bool)});
    private static void Postfix(Holdable __instance, Character user, ref bool __result)
    {
        if (!__result || __instance is not ClassicMount mount || user == null || Screen.Selected == GameMain.SubEditorScreen) return;
        __result = Position?.Invoke(mount,new object[]{user,true}) is Vector2 point && mount.Accepts(point,user);
    }
}

// Native fixtures on exterior backgrounds are already supported. On a bare shell, resolve a camera
// attachment against the actual rotated wall body so native save, detach and relocation use the same sub.
[HarmonyPatch]
internal static class EngineeringHullMount
{
    internal static Structure? Backing(Vector2 point,Holdable device)
    {
        Structure? ordinary=Structure.GetAttachTarget(point);
        if (ordinary!=null || device is not ClassicMount mount || (device.Item.Prefab.Identifier!="classiccamera" && !mount.IsHullTool && device.Item.Prefab.Identifier!="classiccurrentmeter" && device.Item.Prefab.Identifier!="classicdiveanchor" && device.Item.Prefab.Identifier!="classictoweye" && device.Item.GetComponent<PhysicsFoundation.Ropes.ClassicWinch>()==null) || Hull.FindHull(point)!=null)
            return ordinary;
        foreach(var wall in Structure.WallList)
            if (wall.Submarine!=null && wall.HasBody && !wall.IsPlatform && wall.IsMouseOn(point)) return wall;
        return null;
    }
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Holdable),"CanBeAttached",new[]{typeof(Character),typeof(IEnumerable<Item>).MakeByRefType(),typeof(bool)});
        yield return AccessTools.Method(typeof(Holdable),"CanBeDeattached");
        yield return AccessTools.Method(typeof(Holdable),"CheckAttachTargets");
    }
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> original)
    {
        var native=AccessTools.Method(typeof(Structure),nameof(Structure.GetAttachTarget),new[]{typeof(Vector2)});
        var resolve=AccessTools.Method(typeof(EngineeringHullMount),nameof(Backing));
        foreach(var op in original){
            if(op.Calls(native)){
                var instance=new CodeInstruction(OpCodes.Ldarg_0);
                instance.MoveLabelsFrom(op);
                yield return instance;
                yield return new CodeInstruction(OpCodes.Call,resolve);
            }else yield return op;
        }
    }
}
