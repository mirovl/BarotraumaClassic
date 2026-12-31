using System;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Engineering;
using Microsoft.Xna.Framework;
using FarseerPhysics;
using FarseerPhysics.Dynamics;

namespace BarotraumaLegacyRestoration.Industry;

// Ore identity belongs to native LevelResource/Inventory. Only the authoritative update consumes inputs.
public sealed partial class ClassicIndustryUnit : Powered, IServerSerializable
{
    private static readonly float[] DiscSampleOffsets={-.6f,.6f,-.92f,.92f};
    private const float Step = .25f, Reach = 210f;
    private const string IronCore = "classicironcore", CopperCore = "classiccoppercore";
    private float elapsed, work;
#if CLIENT
    private RockBox? targetRock;
    private float rockSeconds;
#endif
    private ushort currentInput;
    private byte lastReported = 255, lastProgress;
    private enum Activity : byte { Idle, Searching, Cutting, Full, Milling, Salvaging }
    private Activity activity;
    private bool Drill => Item.Prefab.Identifier == "classicoredrill";
    internal static bool IsSaw(Item item) => item.Prefab.Identifier.Value is "classicdiscsaw" or "classicdiscsawturret";
    private bool Saw => IsSaw(Item);
    private double triggerUntil;
#if CLIENT
    internal float DiscPhase { get; private set; }
#endif
    internal bool Installed => Item.Prefab.Identifier=="classicdiscsawturret"
        ? Item.Submarine!=null && Item.ParentInventory==null
        : Item.GetComponent<ClassicMount>()?.Attached==true;
    private bool Mounted => Item.Condition>0 && Installed;
    private bool Ready => LegacyConfig.IndustryEnabled && Mounted && (DriveEnabled || Saw && Timing.TotalTime < triggerUntil);

    [Serialize(false, IsPropertySaveable.Yes)]
    public bool DriveEnabled { get; set; }
    private int heading;
    [Serialize(0, IsPropertySaveable.Yes)]
    public int Bearing { get => heading; set => heading = Math.Clamp(value,-180,180); }
    // Native conditionals can read public getters without assigning XML defaults.
    public bool Cutting => activity is Activity.Cutting or Activity.Salvaging or Activity.Milling;
    [Serialize(0, IsPropertySaveable.No)]
    public int Progress { get; private set; }

    public ClassicIndustryUnit(Item item, ContentXElement element) : base(item,element) => IsActive = true;
    internal Item? PowerPack()
    {
        bool loaderFound=false;
        Item? empty=null;
        foreach (var link in Item.linkedTo)
        {
            if (link is not Item loader || loader.Prefab.Identifier!="coilgunloader" || loader.Submarine!=Item.Submarine) continue;
            loaderFound=true;
            if (loader.Condition<=0 || loader.OwnInventory==null) continue;
            for (int i=0;i<loader.OwnInventory.Capacity;i++)
            {
                var pack=loader.OwnInventory.GetItemAt(i);
                if (pack?.Prefab.Identifier!=ClassicSawPowerPack.Id) continue;
                if (pack.Condition>0) return pack;
                empty=pack;
            }
        }
        // Earlier portable heads had a hopper and no linked loader. Preserve that existing installation.
        if (!loaderFound && Item.Prefab.Identifier=="classicdiscsaw" && Installed && Item.OwnInventory is {} hopper)
        {
            for(int i=0;i<hopper.Capacity;i++)
            {
                var pack=hopper.GetItemAt(i);
                if(pack?.Prefab.Identifier!=ClassicSawPowerPack.Id) continue;
                if(pack.Condition>0)return pack;
                empty=pack;
            }
        }
        return empty;
    }
    public override bool HasPower => Saw ? PowerPack() is {Condition:>0} : base.HasPower;
    public override float GetCurrentPowerConsumption(Connection? connection = null) =>
        !Saw && Ready ? base.GetCurrentPowerConsumption(connection) : 0f;

    public override void ReceiveSignal(Signal signal, Connection connection)
    {
        base.ReceiveSignal(signal,connection);
        if (GameMain.NetworkMember?.IsClient == true || !LegacyConfig.IndustryEnabled || !Mounted) return;
        if (Saw && connection.Name == "trigger_in") triggerUntil = signal.value == "0" ? 0 : Timing.TotalTime + .32;
        if (connection.Name == "set_state" && signal.value is "1" or "0") DriveEnabled = signal.value == "1";
        if (connection.Name == "set_direction" && int.TryParse(signal.value, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int degrees)) Bearing = degrees;
    }

    public override void UpdateBroken(float deltaTime, Camera cam)
    {
        base.UpdateBroken(deltaTime,cam);
#if CLIENT
        StopSounds(ActionType.OnUse);
#endif
        if (GameMain.NetworkMember?.IsClient != true && activity != Activity.Idle) Report(Activity.Idle,0);
    }
    public override void Update(float deltaTime, Camera cam)
    {
        base.Update(deltaTime,cam);
#if CLIENT
        if (Saw && Ready && HasPower) DiscPhase = MathHelper.WrapAngle(DiscPhase + deltaTime * 13f);
        if (Cutting && Mounted && LegacyConfig.IndustryEnabled && HasPower) PlaySound(ActionType.OnUse); else StopSounds(ActionType.OnUse);
#endif
        if (GameMain.NetworkMember?.IsClient == true) return;
        elapsed += deltaTime;
        if (elapsed < Step) return;
        float dt = Math.Min(elapsed,.5f);
        elapsed = 0;
        if (!Ready || !HasPower || Entity.Spawner == null || Level.Loaded == null) { Report(Activity.Idle,0); return; }
        if (Saw)
        {
            var pack=PowerPack();
            if(pack==null || pack.Condition<=0){Report(Activity.Idle,0);return;}
            dt=Math.Min(dt,pack.Condition*ClassicSawPowerPack.EnergyPerCondition/ClassicSawPowerPack.MotorLoad);
            float cost=dt*ClassicSawPowerPack.MotorLoad/ClassicSawPowerPack.EnergyPerCondition;
            pack.Condition=cost>=pack.Condition-.00001f ? 0f : pack.Condition-cost;
        }
        if (Drill || Saw) Bore(Level.Loaded,dt); else Mill(dt);
        if (Cutting) Atmospherics.Atmosphere.Warm(Item.CurrentHull,dt*(Drill?6500:9500));
        if (Cutting) Item.Condition = Math.Max(0,Item.Condition - dt * (Saw ? .18f : Drill ? .095f : .042f));
    }

    private void Report(Activity next, int percent)
    {
#if CLIENT
        if(next!=Activity.Cutting){targetRock=null;rockSeconds=0;}
#endif
        activity = next;
        Progress = Math.Clamp(percent,0,100);
        if (next == Activity.Idle && lastReported == (byte)Activity.Idle) return;
        Item.SendSignal(Cutting ? "1" : "0","active_out");
        Item.SendSignal(Progress.ToString(CultureInfo.InvariantCulture),"progress_out");
        var inv = Item.OwnInventory;
        if (inv != null) {
            int occupied = 0;
            for (int i=0;i<inv.Capacity;i++) if (!inv.IsSlotEmpty(i)) occupied++;
            Item.SendSignal((100 * occupied / inv.Capacity).ToString(CultureInfo.InvariantCulture),"fill_out");
        }
#if SERVER
        if (lastReported != (byte)next || Math.Abs(Progress-lastProgress)>=5 || Progress==100 && lastProgress!=100)
            if (GameMain.Server != null) Item.CreateServerEvent(this);
#endif
        lastReported=(byte)next;
        lastProgress=(byte)(Progress/5*5);
    }
#if SERVER
    public void ServerEventWrite(IWriteMessage msg,Client c,NetEntityEvent.IData? extraData=null)
    { msg.WriteByte((byte)activity); msg.WriteByte((byte)Progress); }
#else
    public void ClientEventRead(IReadMessage msg,float sendingTime)
    {
        if (msg.LengthBits-msg.BitPosition < 16) return;
        byte state=msg.ReadByte(), p=msg.ReadByte();
        activity=state<=(byte)Activity.Salvaging?(Activity)state:Activity.Idle;
        Progress=Math.Min((int)p,100);
    }
#endif
    private static bool Core(Item i) => i.Prefab.Identifier.Value is IronCore or CopperCore;
    private static bool NearProtected(Level level,Vector2 point)
    {
        if (Vector2.DistanceSquared(point,level.StartPosition)<1600*1600 ||
            Vector2.DistanceSquared(point,level.EndPosition)<1600*1600) return true;
        foreach (var sub in Submarine.Loaded)
            if (sub.Info.IsOutpost && Vector2.DistanceSquared(point,sub.WorldPosition) <
                MathF.Pow(Math.Max(sub.Borders.Width,sub.Borders.Height)+500,2)) return true;
        return false;
    }

    internal const float SawReach = 114f;
    private void Bore(Level level,float dt)
    {
        float a = Saw && Item.GetComponent<Turret>() is { } turret ? -turret.BarrelRotation : MathHelper.ToRadians(Bearing)+Item.RotationRad;
        float reach = Saw ? SawReach * Item.Scale - 4f : Reach;
        Vector2 axis=new(MathF.Cos(a),MathF.Sin(a));
        Vector2 localAxis=axis;
        if (PhysicsFoundation.HullRoll.TryFrame(Item.Submarine,out var frame)) axis=frame.WorldVector(localAxis);
        Vector2 start=Item.WorldPosition+axis*4, end=start+axis*reach;
        if (NearProtected(level,start) || NearProtected(level,end) || Hull.FindHull(start+axis*26)!=null || Item.OwnInventory==null)
        { Report(Activity.Searching,0); return; }
        // Outside a sub, terrain and mineral triggers are in world physics coordinates. Hull walls
        // live in the sub's local physics space; never cut through the opposite side of the hull.
        Vector2 local = Item.Position+localAxis*4;
        var support=Item.GetComponent<ClassicMount>()?.AttachTargetStructure;
        var obstruction=Submarine.PickBody(ConvertUnits.ToSimUnits(local),ConvertUnits.ToSimUnits(local+localAxis*reach),
            null,Category.Cat1,true,f => f.Body.UserData is Structure s && s.Submarine==Item.Submarine && s!=support && !s.IsPlatform);
        if (obstruction!=null) end=start+axis*reach*Submarine.LastPickedFraction;
        var body=Submarine.PickBody(ConvertUnits.ToSimUnits(start),ConvertUnits.ToSimUnits(end),null,
            Category.Cat8|Category.Cat1,false,f => f.Body.UserData != Item.Submarine && (!f.IsSensor || f.Body.UserData is Item i && Core(i)),true);
        Vector2 hit=ConvertUnits.ToDisplayUnits(Submarine.LastPickedPosition);
        if(Saw)
        {
            Vector2 centre=Item.WorldPosition+axis*(82*Item.Scale);
            float radius=32*Item.Scale;
            var across=new Vector2(-axis.Y,axis.X);
            var localAcross=new Vector2(-localAxis.Y,localAxis.X);
            foreach(float offset in DiscSampleOffsets)
            {
                if(body!=null && Vector2.DistanceSquared(hit,centre)<=(radius+1)*(radius+1))break;
                body=null;
                float chord=radius*MathF.Sqrt(1-offset*offset);
                var edge=centre+across*(offset*radius);
                var head=local+localAcross*(offset*radius);
                float distance=82*Item.Scale+chord-4;
                // Both the local hull and intervening world objects can shield the side of the wheel.
                if(Submarine.PickBody(ConvertUnits.ToSimUnits(head),ConvertUnits.ToSimUnits(head+localAxis*distance),null,
                    Category.Cat1,true,f=>f.Body.UserData is Structure wall && wall.Submarine==Item.Submarine && wall!=support && !wall.IsPlatform)!=null)continue;
                body=Submarine.PickBody(ConvertUnits.ToSimUnits(start+across*(offset*radius)),ConvertUnits.ToSimUnits(edge+axis*chord),null,
                    Category.Cat8|Category.Cat1,false,f=>!f.IsSensor && f.Body.UserData!=Item.Submarine,true);
                hit=ConvertUnits.ToDisplayUnits(Submarine.LastPickedPosition);
            }
            if(Vector2.DistanceSquared(hit,centre)>(radius+1)*(radius+1))body=null;
        }
#if CLIENT
        // Salvage performs its own raycasts. Retain the winning geological contact.
        var rockFixture=body==null?null:Submarine.LastPickedFixture;
#endif
        if (!Saw && body?.UserData is Item ore && Core(ore) && ore.Submarine==null && ore.ParentInventory==null &&
            ore.GetComponent<Holdable>()?.Attached==true) { Mine(ore,dt); return; }
        if (!Saw && Salvage(level,start,body==null?end:hit,dt)) return;
        if (body!=null)
            foreach (var wall in level.ExtraWalls)
                if (wall is DestructibleLevelWall {Destroyed:false} ice && ice.Body==body) {
                    ice.AddDamage(9f*dt*(.5f+.5f*Item.ConditionPercentage/100),hit);
                    Report(Activity.Cutting,(int)(100*ice.Damage/ice.MaxHealth)); return;
                }
#if CLIENT
        if(rockFixture!=null && GameMain.NetworkMember==null && LegacyConfig.TerrainSetting?.Value==true)
        {
            var bite=RockBox.At(hit,axis);
            if(TerrainExcavation.Allowed(level,rockFixture,bite))
            {
                if(targetRock!=bite){targetRock=bite;rockSeconds=0;}
                float seconds = TerrainWork.Hardness(level) * (Saw ? 1.1f : 1.5f);
                rockSeconds=seconds*RockWorkProgress.Add(bite,dt*(.5f+.5f*Item.ConditionPercentage/100)/seconds,hit);
                if(rockSeconds>=seconds)
                {
                    if(TerrainExcavation.Busy){rockSeconds=seconds;Report(Activity.Cutting,99);return;}
                    bool completed=TerrainWork.Commit(level,rockFixture,bite,Saw ? TerrainMethod.Saw : TerrainMethod.Drill,hit-axis*12,Item);
                    rockSeconds=0;
                    Report(completed?Activity.Cutting:Activity.Searching,completed?100:0);
                    return;
                }
                var hull=Item.Submarine?.PhysicsBody?.FarseerBody;
                if(hull?.BodyType==BodyType.Dynamic && Math.Abs(hull.AngularVelocity)<.15f)
                    hull.ApplyLinearImpulse(-axis*Math.Min(60,hull.Mass*.018f)*dt,ConvertUnits.ToSimUnits(hit));
                Report(Activity.Cutting,(int)(100*rockSeconds/seconds));return;
            }
        }
#endif
        Report(Activity.Searching,0);
    }

    private void Mine(Item ore,float dt)
    {
        var inv=Item.OwnInventory;
        if (!inv.CanBePut(ore)) { Report(Activity.Full,0); return; }
        var resource=ore.GetComponentByName("LevelResource".ToIdentifier());
        if (resource==null || !resource.SerializableProperties.TryGetValue("deattachtimer".ToIdentifier(),out var timer) ||
            !resource.SerializableProperties.TryGetValue("deattachduration".ToIdentifier(),out var duration)) return;
        float total=(float)duration.GetValue(resource);
        float next=Math.Min(total,(float)timer.GetValue(resource)+dt*5f*(.5f+.5f*Item.ConditionPercentage/100));
        timer.TrySetValue(resource,next);
        if (ore.GetComponent<Holdable>()?.Attached==false) {
            // The native DeattachTimer setter sends its own server event.
            inv.TryPutItem(ore,null);
        }
        Report(Activity.Cutting,(int)(100*next/total));
    }

    private bool Salvage(Level level,Vector2 from,Vector2 to,float dt)
    {
        if (level.Wrecks==null || level.Wrecks.Count==0) return false;
        Vector2 segment=to-from;
        float length=segment.Length();
        if (length<1) return false;
        Vector2 direction=segment/length;
        Item? nearest=null;
        foreach (var wreck in level.Wrecks) {
            if (wreck.Removed || wreck.Info.Type!=SubmarineType.Wreck ||
                Vector2.Distance(from,wreck.WorldPosition)>Math.Max(wreck.Borders.Width,wreck.Borders.Height)+Reach) continue;
            foreach (var part in Item.ItemList) {
                if (part.Submarine!=wreck || part.ParentInventory!=null || part.IsInRemoveQueue || part.Condition<=0 ||
                    part.Prefab.Identifier.Value is not ("junctionbox" or "smallpump" or "lamp") ||
                    part.Indestructible || part.InvulnerableToDamage || part.NonInteractable || part.IsSalvageMissionItem ||
                    part.OwnInventory!=null || part.Connections?.Any(c=>c.Wires.Any())==true) continue;
                float along=Vector2.Dot(part.WorldPosition-from,direction);
                if (along<0 || along>length || Vector2.DistanceSquared(part.WorldPosition,from+direction*along)>22*22) continue;
                if (Submarine.PickBody(ConvertUnits.ToSimUnits(from-wreck.Position),ConvertUnits.ToSimUnits(part.Position),
                    null,Category.Cat1,true,f=>f.Body.UserData is Structure s && s.Submarine==wreck && !s.IsPlatform)!=null) continue;
                nearest=part; length=along;
            }
        }
        if (nearest==null) return false;
        var metal=ItemPrefab.Prefabs["scrap".ToIdentifier()];
        if (!Item.OwnInventory.CanProbablyBePut(metal)) { Report(Activity.Full,0); return true; }
        nearest.Condition=Math.Max(0,nearest.Condition-dt*6f);
        if (nearest.Condition<=0) {
            Entity.Spawner.AddItemToRemoveQueue(nearest);
            Entity.Spawner.AddItemToSpawnQueue(metal,Item.OwnInventory);
        }
        Report(Activity.Salvaging,100-(int)nearest.ConditionPercentage);
        return true;
    }

    private void Mill(float dt)
    {
        var inv=Item.OwnInventory;
        var raw=inv?.AllItems.FirstOrDefault(i=>Core(i) && !i.IsInRemoveQueue && i.Condition>0);
        if (raw==null) { currentInput=0; work=0; Report(Activity.Searching,0); return; }
        if(currentInput!=raw.ID) { currentInput=raw.ID; work=0; }
        var product=ItemPrefab.Prefabs[(raw.Prefab.Identifier==IronCore ? "iron" : "copper").ToIdentifier()];
        if (!inv!.CanProbablyBePut(product)) { Report(Activity.Full,(int)(100*work)); return; }
        work+=dt*(.5f+.5f*Item.ConditionPercentage/100)/(raw.Prefab.Identifier==IronCore?6f:9f);
        if (work>=1) {
            Entity.Spawner.AddItemToRemoveQueue(raw);
            Entity.Spawner.AddItemToSpawnQueue(product,inv);
            currentInput=0; work=0;
            Report(Activity.Milling,100);
        } else Report(Activity.Milling,(int)(100*work));
    }
}
