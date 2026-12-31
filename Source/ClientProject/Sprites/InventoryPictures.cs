using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Sprites;

internal static partial class LegacySpriteManager
{
    private sealed record IconCell(string Page, Rectangle Packed, bool Explicit, bool Fallback);
    private sealed record IconBinding(Dictionary<Rectangle,IconCell> Cells, bool IsFallback);
    private static Dictionary<string,Dictionary<Rectangle,IconCell>> iconSources = new(StringComparer.OrdinalIgnoreCase);
    private static ConditionalWeakTable<Sprite,IconBinding> iconBindings = new();
    // Independently decoded pages, owned by this manager and disposed between frames with the mod pool.
    // Neither native sprites nor GUIImage nor the native texture refcounter ever reference these pages.
    private static readonly Dictionary<(string Page,bool Compress),Texture2D?> iconPages = new();

    private static void LoadInventoryIconIndex()
    {
        iconSources = new(StringComparer.OrdinalIgnoreCase);
        if (!authenticProfile) { return; }
        string dir=Path.Combine(LegacyPaths.ModDir,"Content","IconQuality");
        string path=Path.Combine(dir,"icons.xml");
        if (!File.Exists(path)) { return; }
        try
        {
            var next=new Dictionary<string,Dictionary<Rectangle,IconCell>>(StringComparer.OrdinalIgnoreCase);
            var root=XDocument.Load(path).Root!;
            if((string?)root.Attribute("profile")!="Authentic")return;
            foreach(var e in root.Elements("Cell"))
            {
                string sheet=(string)e.Attribute("source")!;
                var source=ParseRect((string?)e.Attribute("rect")) ?? throw new InvalidDataException(sheet);
                int page=(int)e.Attribute("page")!, x=(int)e.Attribute("x")!, y=(int)e.Attribute("y")!;
                if(page<0 || source.Width<=0 || source.Height<=0 || x<0 || y<0 ||
                    x+source.Width>1024 || y+source.Height>1024)throw new InvalidDataException(sheet);
                if(!next.TryGetValue(sheet,out var cells))next[sheet]=cells=new();
                cells.Add(source,new IconCell(Path.Combine(dir,$"page-{page}.png"),new Rectangle(x,y,source.Width,source.Height),
                    (bool)e.Attribute("explicit")!,(bool)e.Attribute("fallback")!));
            }
            iconSources=next;
        }
        catch(Exception ex){LegacyLogger.Warning($"Inventory icon index: {ex.Message}");}
    }

    private static void BindInventoryPictures(ItemPrefab item)
    {
        if(item.ContentPackage!=ContentPackageManager.VanillaCorePackage || iconSources.Count==0)return;
        void Bind(Sprite? sprite,bool fallback)
        {
            string? path=sprite?.FilePath?.Value;
            string root=redirects.VanillaContentRoot;
            if(sprite==null || path==null || !IsVanillaContentPath(path,root))return;
            string full=Path.GetFullPath(path,Path.GetDirectoryName(root.TrimEnd('/','\\'))!);
            string sheet=Path.GetRelativePath(root,full).Replace('\\','/');
            if(iconSources.TryGetValue(sheet,out var cells))iconBindings.AddOrUpdate(sprite,new IconBinding(cells,fallback));
        }
        if(item.InventoryIcon!=null)Bind(item.InventoryIcon,false);
        else Bind(item.Sprite,true);
    }

    private static IconCell? FindInventoryPicture(Sprite sprite)
    {
        if(SpriteOverrides.TryGetValue(sprite,out _) || !iconBindings.TryGetValue(sprite,out var binding) ||
            !binding.Cells.TryGetValue(sprite.SourceRect,out var cell))return null;
        return (binding.IsFallback?cell.Fallback:cell.Explicit)?cell:null;
    }

    private static string DescribeInventoryPicture(ItemPrefab prefab)
    {
        Sprite? sprite=prefab.InventoryIcon??prefab.Sprite;
        if(sprite==null)return "no item picture";
        if(SpriteOverrides.TryGetValue(sprite,out _))return "original sprite binding takes precedence";
        var cell=FindInventoryPicture(sprite);
        if(cell==null)return "existing sprite route";
        bool enabled=texturePoolActive && LegacyConfig.LegacySprites && LegacyConfig.LegacyStyledModernContent;
        bool loaded=MainThreadDispatcher.IsMainThread && iconPages.TryGetValue((cell.Page,sprite.Compress),out var page) &&
            page!=null && !page.IsDisposed;
        return $"Authentic {Path.GetFileName(cell.Page)} {cell.Packed}, enabled={enabled}, page loaded={loaded}";
    }

    internal static bool TryGetInventoryPicture(Sprite sprite,Rectangle? requested,out Texture2D texture,out Rectangle source)
    {
        texture=null!;source=default;
        if(!texturePoolActive || !LegacyConfig.LegacySprites || !LegacyConfig.LegacyStyledModernContent ||
            !MainThreadDispatcher.IsMainThread || requested.HasValue && requested.Value!=sprite.SourceRect)return false;
        var cell=FindInventoryPicture(sprite);
        if(cell==null)return false;
        var key=(cell.Page,sprite.Compress);
        if(!iconPages.TryGetValue(key,out var loaded))
        {
            try
            {
                string path=ExperimentalArtCache.ForClassic(cell.Page);
                using var stream=File.OpenRead(path);
                loaded=TextureLoader.FromStream(stream,path,sprite.Compress);
                if(loaded?.Width!=1024 || loaded.Height!=1024){loaded?.Dispose();loaded=null;}
            }
            catch(Exception ex){LegacyLogger.Warning($"Inventory picture {cell.Page}: {ex.Message}");}
            iconPages[key]=loaded;
        }
        if(loaded==null || loaded.IsDisposed)return false;
        texture=loaded;source=cell.Packed;return true;
    }

    private static void ReleaseInventoryPictures()
    {
        iconBindings=new();iconSources.Clear();
        foreach(var page in iconPages.Values)page?.Dispose();
        iconPages.Clear();
    }
}

// These calls use the native override/icon/current-world-sprite selection and instance tint.
// A world sprite may be used as an icon only during one of these UI draws.
[HarmonyPatch]
internal static class InventoryPictureScope
{
    [ThreadStatic] private static int depth;
    internal static bool Active=>depth>0;
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach(var (type,name) in new[]{(typeof(Inventory),"DrawSlot"),(typeof(Inventory),"DrawFront"),
            (typeof(Fabricator),"DrawInputOverLay"),(typeof(Fabricator),"DrawOutputOverLay")})
        {
            var method=AccessTools.Method(type,name);
            if(method!=null)yield return method;
            else LegacyLogger.Warning($"Inventory picture fallback: {type.Name}.{name} missing");
        }
    }
    [HarmonyPriority(Priority.First + 1)]
    private static void Prefix(out bool __state){depth++;__state=true;}
    private static void Finalizer(bool __state){if(__state)depth--;}
}

// Replace only the draw that uses GUIImage's own origin. Styled frames, icons for conditions,
// fonts and the selection geometry retain the exact arguments used by the engine.
[HarmonyPatch(typeof(GUIImage),"Draw",typeof(SpriteBatch))]
internal static class InventoryPictureGuiPatch
{
    internal static string Status {get;private set;}="unbound";
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code=instructions.ToList();
        var draw=AccessTools.Method(typeof(SpriteBatch),"Draw",new[]{typeof(Texture2D),typeof(Vector2),typeof(Rectangle?),
            typeof(Color),typeof(float),typeof(Vector2),typeof(float),typeof(SpriteEffects),typeof(float)});
        var origin=AccessTools.Field(typeof(GUIImage),"origin");
        var sites=Enumerable.Range(0,code.Count).Where(i=>code[i].Calls(draw) && origin!=null &&
            code.Skip(Math.Max(0,i-18)).Take(Math.Min(i,18)).Any(c=>c.LoadsField(origin))).ToArray();
        if(sites.Length!=1){Status=$"vanilla ({sites.Length} bindings)";LegacyLogger.Warning(Status);return code;}
        int at=sites[0];
        var owner=new CodeInstruction(OpCodes.Ldarg_0);
        owner.labels.AddRange(code[at].labels);code[at].labels.Clear();
        code.Insert(at,owner);
        code[at+1].opcode=OpCodes.Call;code[at+1].operand=AccessTools.Method(typeof(InventoryPictureGuiPatch),nameof(Submit));
        Status="bound";return code;
    }
    private static void Submit(SpriteBatch batch,Texture2D texture,Vector2 position,Rectangle? source,Color color,
        float rotation,Vector2 origin,float scale,SpriteEffects effects,float depth,GUIImage owner)
    {
        if(owner.Sprite is {} sprite && LegacySpriteManager.TryGetInventoryPicture(sprite,source,out var page,out var packed))
        {texture=page;source=packed;}
        batch.Draw(texture,position,source,color,rotation,origin,scale,effects,depth);
    }
}
