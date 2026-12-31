using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Campaign;

internal static class LegacyCampaignMapManager
{
    internal static bool Painting;
    private static bool alive, attempted;
    private static readonly Func<Map,Location,bool>? InFog = AccessTools.Method(typeof(Map),
        "IsInFogOfWar", new[]{typeof(Location)})?.CreateDelegate<Func<Map,Location,bool>>();
    private static readonly AccessTools.FieldRef<Map,Vector2> Vessel = AccessTools.FieldRefAccess<Map,Vector2>("currLocationIndicatorPos");
    private static readonly string[] Names = { "beacon", "city", "military", "research" };
    private static readonly Texture2D?[] symbols = new Texture2D?[4], backgrounds = new Texture2D?[4];
    private static readonly bool[] triedBackground = new bool[4];
    private static Texture2D? ice, crack;
    private static MapGenerationParams? zoomOwner;
    private static float savedMin;
    private static WeakReference<GUICustomComponent>? resized;
    private static Vector2 previousSize, applied;
    private static readonly List<Rectangle> occupied = new(128);
    private static bool Enabled => alive && LegacyConfig.LegacyCampaignMap && InFog != null &&
        CampaignMapPatches.NodesReady && CampaignMapPatches.LinksReady && !Compatibility.CompatibilityManager.PreserveSpecialistMap;

    public static void Init()
    {
        if (alive) return;
        alive = true;
        Services.HookService.RegisterHook<PluginCampaignMapBeforeDrawDelegate>(BeforeMap);
        Services.HookService.RegisterHook<PluginCampaignMapAfterDrawDelegate>(AfterMap);
    }

    public static void OnContentLoaded() => OnSettingChanged(Enabled);

    public static void OnSettingChanged(bool enabled)
    {
        RestoreSize();
        if (zoomOwner != null && zoomOwner.MinZoom == .5f) zoomOwner.MinZoom = savedMin;
        zoomOwner = null;
        if (enabled && Enabled && MapGenerationParams.Instance is { } p && p.MinZoom > .5f)
        {
            zoomOwner = p;
            savedMin = p.MinZoom;
            p.MinZoom = .5f;
        }
    }

    // Only the native map's parent shrinks. Both Update and Draw read the same Rect,
    // including the scissor, hit tests and the bottom news ticker.
    private static void RestoreSize()
    {
        if (resized != null && resized.TryGetTarget(out var view) && view.Parent?.RectTransform is { } t &&
            t.RelativeSize == applied) t.Resize(previousSize);
        resized = null;
    }

    internal static void Arrange(GUICustomComponent view)
    {
        var panel = GameMain.GameSession?.Campaign?.CampaignUI?.LocationInfoPanel;
        bool split = Enabled && panel?.Visible == true && view.Parent?.Parent == panel.Parent;
        if (resized != null)
        {
            if (split && resized.TryGetTarget(out var old) && old == view) return;
            RestoreSize();
        }
        if (!split || view.Parent is not { } back || panel == null) return;
        float fraction = (panel.Rect.Left - back.Rect.X - GUI.IntScale(8)) / (float)Math.Max(back.Rect.Width,1);
        if (fraction < .45f || fraction >= .99f) return;
        previousSize = back.RectTransform.RelativeSize;
        applied = new Vector2(previousSize.X * fraction, previousSize.Y);
        resized = new(view);
        back.RectTransform.Resize(applied);
    }

    private static Texture2D? Read(GraphicsDevice device, string name)
    {
        string path = Path.Combine(LegacyPaths.LegacyMap,name);
        try
        {
            using var stream = File.OpenRead(path);
            return Texture2D.FromStream(device,stream);
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Legacy map {name} unavailable: {ex.Message}");
            return null;
        }
    }

    internal static void Begin(GUICustomComponent view)
    {
        Painting = false;
        if (!Enabled) { RestoreSize(); return; }
        if (!attempted)
        {
            attempted = true;
            var device = GameMain.Instance.GraphicsDevice;
            ice = Read(device,"iceSurface.png");
            crack = Read(device,"iceCrack.png");
            for (int i=0;i<4;i++) symbols[i] = Read(device,Names[i]+"Symbol.png");
            LegacyLogger.Info($"Campaign chart: ice={ice != null}, crack={crack != null}, symbols={symbols.Count(t=>t!=null)}");
        }
        if (ice == null || crack == null || symbols[0] == null) { RestoreSize(); return; }
        if (zoomOwner == null && MapGenerationParams.Instance.MinZoom > .5f) OnSettingChanged(true);
        Arrange(view);
        Painting = true;
    }

    private static int Kind(LocationType type)
    {
        string key = type.Identifier.Value;
        if (key.Contains("military", StringComparison.OrdinalIgnoreCase)) return 2;
        if (key.Contains("research", StringComparison.OrdinalIgnoreCase)) return 3;
        return type.HasOutpost ? 1 : 0;
    }

    internal static void Lobby(SpriteBatch batch, GUICustomComponent layer)
    {
        if (!alive || !LegacyConfig.LegacyOutpostMenu || Level.Loaded?.Type != LevelData.LevelType.Outpost ||
            GameMain.GameSession?.Campaign is not { ShowCampaignUI:true } campaign ||
            campaign.Map?.CurrentLocation is not { } location) return;
        int kind = Kind(location.GetLocationTypeToDisplay());
        if (!triedBackground[kind])
        {
            triedBackground[kind] = true;
            backgrounds[kind] = Read(batch.GraphicsDevice,Names[kind]+"background.jpg");
            LegacyLogger.Info($"Campaign lobby: {Names[kind]}, loaded={backgrounds[kind]!=null}");
        }
        if (backgrounds[kind] is not { } texture) return;
        var r = layer.Rect;
        float scale = Math.Max(r.Width/(float)texture.Width,r.Height/(float)texture.Height);
        batch.Draw(texture,r.Center.ToVector2(),null,new Color(228,228,228),0f,
                   new Vector2(texture.Width,texture.Height)*.5f,scale,SpriteEffects.None,0);
    }

    private static bool Secret(Map map, Location site) =>
        site.Biome.IsEndBiome && (!site.Discovered && InFog!(map,site) ||
             map.EndLocations.Count>0 && site!=map.EndLocations[0]);

    private static void BeforeMap(CampaignMode campaign, Map map, SpriteBatch batch, GUICustomComponent view,
                                  float zoom, MapGenerationParams settings)
    {
        if (!Painting || ice == null) return;
        var rect = view.Rect;
        // Legacy's native-scale ice over a dark panel. Opaque modulation prevents
        // the animated modern fog tile seams from showing through. Avoid the outer texel.
        int inset = 4;
        var src = new Rectangle(inset,inset,ice.Width-2*inset,ice.Height-2*inset);
        float scale = Math.Max(1f, Math.Max(rect.Width/(float)src.Width,rect.Height/(float)src.Height));
        batch.Draw(ice,rect.Location.ToVector2(),src,new Color(204,204,204),0,Vector2.Zero,scale,SpriteEffects.None,0);
        occupied.Clear();
        if (!settings.ShowLocations) return;
        Location current = campaign.GetCurrentDisplayLocation() ?? map.CurrentLocation;
        Vector2 center = rect.Center.ToVector2();
        foreach (var edge in map.Connections)
        {
            if (edge != map.SelectedConnection) Route(batch,map,edge,current,rect,center,zoom);
        }
        if (map.SelectedConnection is { } selected && map.Connections.Contains(selected))
            Route(batch,map,selected,current,rect,center,zoom);

        foreach (var site in map.Locations)
        {
            Vector2 point = center + (site.MapPosition + map.DrawOffset) * zoom;
            if (point.X<rect.Left-60 || point.X>rect.Right+60 || point.Y<rect.Top-60 || point.Y>rect.Bottom+60 ||
                Secret(map,site)) continue;
            Symbol(batch,map,site,current,point,zoom);
        }
        Vector2 sub = center + ((Level.Loaded?.Type==LevelData.LevelType.LocationConnection ?
            Vessel(map) : current.MapPosition) + map.DrawOffset)*zoom;
        if (Level.Loaded?.Type != LevelData.LevelType.LocationConnection)
            sub.Y += Diameter(zoom,true)*.52f + GUI.Scale*11;
        if (rect.Contains(sub) && settings.CurrentLocationIndicator is { } ship)
        {
            float width = GUI.Scale * 23;
            ship.Draw(batch,sub,Color.Orange,0,width/ship.size.X);
            Block(sub,width*.55f);
        }
    }

    private static void Block(Vector2 point,float radius)
    {
        occupied.Add(new Rectangle((int)(point.X-radius),(int)(point.Y-radius),(int)(radius*2)+1,(int)(radius*2)+1));
    }

    private static void Route(SpriteBatch sb, Map map, LocationConnection edge, Location current,
                              Rectangle rect, Vector2 center, float zoom)
    {
        var a = edge.Locations[0];
        var b = edge.Locations[1];
        var u = center + (a.MapPosition+map.DrawOffset)*zoom;
        var v = center + (b.MapPosition+map.DrawOffset)*zoom;
        if (Math.Max(u.X,v.X)<rect.Left-12 || Math.Min(u.X,v.X)>rect.Right+12 ||
            Math.Max(u.Y,v.Y)<rect.Top-12 || Math.Min(u.Y,v.Y)>rect.Bottom+12 ||
            Secret(map,a) || Secret(map,b)) return;
        bool next = a==current || b==current;
        bool selected = !edge.Locked && (map.SelectedConnection==edge || Level.Loaded?.LevelData==edge.LevelData);
        bool hover = next && !edge.Locked && map.HighlightedLocation==(a==current ? b : a);
        bool fog = !next && !a.Discovered && !b.Discovered && InFog!(map,a) && InFog(map,b);
        if (fog && edge.Locked) return;
        Color ink = edge.Locked ? new Color(85,65,56) : selected ? new Color(165,20,16) :
            hover ? new Color(174,49,32) : edge.Passed ? new Color(220,225,222) :
            next ? new Color(72,63,52) : new Color(62,60,54);
        float alpha = selected ? 1f : next || hover ? .9f : fog ? .29f : .59f;
        float line = Math.Max(1.05f,GUI.Scale*(selected?3.2f:next?1.95f:1.15f));
        float thickness = Math.Clamp(zoom*(selected?15f:next?12f:9f),6,24);
        if (!fog && edge.IconCount>0)
            Block((u+v)*.5f,Math.Min(zoom*16*edge.IconCount,Vector2.Distance(u,v)*.38f));
        var tex = crack!;
        var source = new Rectangle(0,0,tex.Width,Math.Min(60,tex.Height));
        var start = u;
        int count = Math.Max(edge.CrackSegments.Count,1);
        for (int i=1;i<=count;i++)
        {
            Vector2 end = Vertex(edge,center,map.DrawOffset,zoom,i,count,u,v);
            float length = Vector2.Distance(start,end);
            if (length>.01f)
            {
                GUI.DrawLine(sb,start,end,ink*(alpha*.87f),width:line);
                sb.Draw(tex,start,source,(selected?Color.Red:Color.White)*alpha,
                    MathUtils.VectorToAngle(end-start),new Vector2(0,30),
                    new Vector2((length+.6f)/source.Width,thickness/source.Height),SpriteEffects.None,0);
            }
            start=end;
        }
    }

    // Route already projects both endpoints to cull off-screen edges.
    // Reuse them for every crack segment, keeping interpolation in screen coordinates.
    internal static Vector2 Vertex(LocationConnection edge,Vector2 center,Vector2 offset,float zoom,
                                   int i,int count,Vector2 u,Vector2 v)
    {
        if (i==0) return u;
        if (i==count) return v;
        float t = i/(float)count;
        Vector2 end = Vector2.Lerp(u,v,t);
        // Keep the central marker rail straight. Preserve a little of the generated
        // fracturing near either end without moving the terminals or inventing edges.
        if (i<count && (t<.25f || t>.75f))
        {
            Vector2 original = center+(edge.CrackSegments[i-1][1]+offset)*zoom;
            var d = original-end;
            end += d * Math.Min(.5f,3.5f/Math.Max(1,d.Length()));
        }
        return end;
    }

    private static float Diameter(float zoom,bool current) =>
        Math.Clamp(zoom*49f,24f*GUI.Scale,61f*GUI.Scale)*(current?1.12f:1f);

    private static void Symbol(SpriteBatch sb,Map map,Location site,Location current,Vector2 point,float zoom)
    {
        bool here = current==site, near = false;
        foreach (var edge in current.Connections)
            if (!edge.Locked && edge.OtherLocation(current)==site) { near=true; break; }
        bool known = here || site.Discovered || !InFog!(map,site);
        float distance = Vector2.Distance(site.MapPosition,current.MapPosition);
        float opacity = MathHelper.SmoothStep(near ? .61f : known ? .51f : .31f,known ? .32f : .18f,Math.Clamp(distance/1200f,0,1));
        var type = known ? site.GetLocationTypeToDisplay() : null;
        int kind = type==null ? 0 : Kind(type);
        var symbol = symbols[kind] ?? symbols[0]!;
        float size = Diameter(zoom,here);
        bool selected = site==map.SelectedLocation;
        Color tint = here ? Color.Orange : selected ? new Color(245,71,35) :
            known && site.IsCriticallyRadiated() ? new Color(241,86,47)*.76f :
            near ? new Color(45,133,61)*opacity : new Color(198,235,216)*opacity;
        if (site==map.HighlightedLocation && !here) tint = new Color(220,108,52)*.88f;
        sb.Draw(symbol,point,null,tint,0,new Vector2(symbol.Width,symbol.Height)*.5f,
                size/symbol.Width,SpriteEffects.None,0);
        Block(point,size*.53f);
        if (!known) return;

        if (type!.Identifier=="abandoned" || type.Identifier=="mine")
        {
            var d = new Vector2(.32f,-.32f)*size;
            var mark = new Color(58,54,46)*.84f;
            GUI.DrawLine(sb,point-d,point+d,mark,width:Math.Max(1f,size*.061f));
            if (type.Identifier=="mine")
            {
                var h = new Vector2(.15f,.15f)*size;
                GUI.DrawLine(sb,point+d*.62f-h,point+d*.62f+h,mark,width:size*.07f);
            }
        }
        if (site.Faction?.Prefab is { } faction && (faction.IconSmall ?? faction.Icon) is { } badge)
        {
            var pos = point + new Vector2(-.5f,.39f)*size;
            float w = Math.Clamp(size*.38f,10f*GUI.Scale,20f*GUI.Scale);
            badge.Draw(sb,pos,faction.IconColor*.94f,0,w/badge.size.X);
            Block(pos,w*.53f);
        }
    }

    // Test the two box axes and the segment normal. Vertex can move a point by
    // up to 3.5 pixels. Include that displacement and half the stroke width.
    internal static bool CoversRoute(Rectangle box, Vector2 a, Vector2 b, float padding)
    {
        if (Math.Max(a.X,b.X)<box.Left-padding || Math.Min(a.X,b.X)>box.Right+padding ||
            Math.Max(a.Y,b.Y)<box.Top-padding || Math.Min(a.Y,b.Y)>box.Bottom+padding) return false;
        var d = b-a;
        float x = box.X + box.Width*.5f - a.X, y = box.Y + box.Height*.5f - a.Y;
        return Math.Abs(d.X*y-d.Y*x) <= Math.Abs(d.X)*(box.Height*.5f+padding)
                                     + Math.Abs(d.Y)*(box.Width*.5f+padding);
    }

    private static void AfterMap(CampaignMode campaign,Map map,SpriteBatch batch,GUICustomComponent view,
                                 float zoom,MapGenerationParams settings)
    {
        if (!Painting) return;
        var r = view.Rect;
        if (settings.ShowLocations)
        {
            var current = campaign.GetCurrentDisplayLocation() ?? map.CurrentLocation;
            var safe = r;
            safe.Inflate(-9,-9);
            safe.Height -= GUI.IntScale(40);
            var selected = map.SelectedConnection;
            Vector2 start = default, end = default;
            if (selected != null)
            {
                start = r.Center.ToVector2()+(selected.Locations[0].MapPosition+map.DrawOffset)*zoom;
                end = r.Center.ToVector2()+(selected.Locations[1].MapPosition+map.DrawOffset)*zoom;
            }
            for (int i=0;i<3;i++)
            {
                var site = i==0 ? current : i==1 ? map.SelectedLocation : map.HighlightedLocation;
                if (site==null || i>0 && site==current || i==2 && site==map.SelectedLocation ||
                    Secret(map,site) || !site.Discovered && InFog!(map,site) && site!=current) continue;
                var point = r.Center.ToVector2()+(site.MapPosition+map.DrawOffset)*zoom;
                if (!safe.Contains(point)) continue;
                string text = site.DisplayName.Value;
                var size = GUIStyle.Font.MeasureString(text);
                int gap = (int)Math.Ceiling(Diameter(zoom,i==0)*.56f)+3;
                int w = (int)Math.Ceiling(size.X)+10, h = (int)Math.Ceiling(size.Y)+6;
                for (int j=0;j<12;j++)
                {
                    int x = (int)point.X + (j%2==0?gap:-gap-w);
                    int y = (int)point.Y-h/2+((j/2) switch { 0=>0,1=>-h,2=>h,3=>-2*h,4=>2*h,_=>3*h });
                    var box = new Rectangle(x,y,w,h);
                    if (!safe.Contains(box)) continue;
                    if (selected != null && CoversRoute(box,start,end,5f+2f*GUI.Scale)) continue;
                    bool busy = false;
                    foreach (var other in occupied)
                        if (other.Intersects(box)) { busy=true; break; }
                    if (busy) continue;
                    occupied.Add(box);
                    GUI.DrawRectangle(batch,box,Color.Black*.85f,true);
                    GUIStyle.Font.DrawString(batch,text,new Vector2(x+5,y+3),Color.White);
                    break;
                }
            }
        }
        r.Inflate(-1,-1);
        GUI.DrawRectangle(batch,r,Color.Black,false,thickness:6f);
        GUI.DrawRectangle(batch,r,Color.LightGray,false,thickness:1f);
    }

    public static void Dispose()
    {
        alive = Painting = false;
        OnSettingChanged(false);
        ice?.Dispose(); ice=null;
        crack?.Dispose(); crack=null;
        for (int i=0;i<4;i++)
        {
            symbols[i]?.Dispose(); symbols[i]=null;
            backgrounds[i]?.Dispose(); backgrounds[i]=null;
            triedBackground[i]=false;
        }
        occupied.Clear();
        attempted=false;
    }
}
