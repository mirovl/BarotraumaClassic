using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Reflection;
using Barotrauma;
using Barotrauma.Lights;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static partial class HullRoll
{
    [ThreadStatic] private static VesselFrame? paint;
    [ThreadStatic] private static object? ownerBatch;
    [ThreadStatic] private static int firstQuad;
    private static AccessTools.FieldRef<object,object> batchOf=null!;
    private static AccessTools.FieldRef<object,Array> entriesOf=null!;
    private static AccessTools.FieldRef<object,int> countOf=null!;
    private static AccessTools.FieldRef<object,VertexPositionColorTexture> tl=null!,tr=null!,bl=null!,br=null!;
    private readonly record struct RenderState(VesselFrame? Previous, bool LocalSpace, object? Batch,int Next);
    private static void ApplyPending()
    {
        if (ownerBatch==null || paint is not { } frame) return;
        int end=countOf(ownerBatch);
        var entries=entriesOf(ownerBatch);
        for(int i=firstQuad;i<end;i++)
        {
            var quad=entries.GetValue(i)!;
            Rotate(ref tl(quad).Position,frame,true); Rotate(ref tr(quad).Position,frame,true);
            Rotate(ref bl(quad).Position,frame,true); Rotate(ref br(quad).Position,frame,true);
        }
        firstQuad=end;
    }
    private static void Scope(SpriteBatch batch,Submarine? sub,out RenderState state)
    {
        ApplyPending();
        state = new(paint,Local,ownerBatch,firstQuad);
        paint = TryFrame(sub,out var frame,true) ? frame : null;
        Local = paint.HasValue;
        ownerBatch=batchOf(batch);
        firstQuad=ownerBatch==null?0:countOf(ownerBatch);
    }
    private static void EndPaint(RenderState __state)
    {
        var nestedBatch=ownerBatch;
        ApplyPending();
        paint=__state.Previous; Local=__state.LocalSpace; ownerBatch=__state.Batch;
        firstQuad=ownerBatch==null?0:ReferenceEquals(ownerBatch,nestedBatch)?countOf(ownerBatch):__state.Next;
    }
    // A native Structure can restart the batch inside its section loop as
    // DamageEffectCutoff changes. End may already have inlined DrawBatch when
    // a campaign enables roll. Commit just this scope before the array resets.
    private static IEnumerable<CodeInstruction> StructureFlushes(IEnumerable<CodeInstruction> instructions)
    {
        var end=AccessTools.Method(typeof(SpriteBatch),"End",Type.EmptyTypes);
        int sites=0;
        foreach(var instruction in instructions)
        {
            if(instruction.Calls(end))
            {
                sites++;
                instruction.opcode=OpCodes.Call;
                instruction.operand=AccessTools.Method(typeof(HullRoll),nameof(EndSections));
            }
            yield return instruction;
        }
        if(sites!=1)throw new InvalidOperationException("Expected one native damage batch boundary.");
    }
    private static void EndSections(SpriteBatch batch)
    {
        if(ownerBatch==null || !ReferenceEquals(ownerBatch,batchOf(batch))) { batch.End();return; }
        // Keep firstQuad at the committed end until the native flush. If
        // BeforeFlush does run, its second pass over that interval is empty.
        ApplyPending();
        batch.End();
        firstQuad=0;
    }
    private static void BeforeFlush(object __instance)
    {
        if(ReferenceEquals(__instance,ownerBatch)){ApplyPending();firstQuad=0;}
    }
    private static void PaintEntity(Entity __instance,SpriteBatch __0,out RenderState __state) => Scope(__0,__instance.Submarine,out __state);
    private static void PaintRagdoll(Ragdoll __instance,SpriteBatch spriteBatch,out RenderState __state) => Scope(spriteBatch,__instance.Character.Submarine,out __state);
    private static void PaintLimb(Limb __instance,SpriteBatch spriteBatch,out RenderState __state) => Scope(spriteBatch,__instance.character.Submarine,out __state);
    private static void PaintLight(LightSource __instance,SpriteBatch spriteBatch,out RenderState __state) => Scope(spriteBatch,__instance.ParentSub,out __state);
    private static void Volume(LightSource __instance,SpriteBatch spriteBatch,ref Matrix transform,out RenderState __state)
    {
        Scope(spriteBatch,__instance.ParentSub,out __state);
        if (paint is not { } f || !__instance.CastShadows) return;
        var origin=new Vector3(f.WorldOrigin,0);
        transform=Matrix.CreateTranslation(-origin)*Matrix.CreateRotationZ(f.Angle)*Matrix.CreateTranslation(origin)*transform;
    }
    private static void ScopeMethod(Type type,string name,string prefix,Type[]? args=null)
        => Hook(AccessTools.Method(type,name,args),prefix,final:nameof(EndPaint));
    private static AccessTools.FieldRef<object,MapEntity> shadowOwner=null!;
    private static AccessTools.FieldRef<object,VertexPositionColor[]> shadowPoints=null!;
    private static AccessTools.FieldRef<object,VertexPositionTexture[]> penumbraPoints=null!;
    private static AccessTools.FieldRef<object,int> shadowCount=null!, penumbraCount=null!;
    static partial void BindClient()
    {
        Type[] mapDraw={typeof(SpriteBatch),typeof(bool),typeof(bool)};
        foreach(var type in new[]{typeof(Item),typeof(Structure),typeof(Hull),typeof(Gap),typeof(WayPoint)})
        {
            var method=AccessTools.DeclaredMethod(type,"Draw",mapDraw);
            if(method!=null) Hook(method,nameof(PaintEntity),final:nameof(EndPaint));
        }
        ScopeMethod(typeof(Structure),"DrawDamage",nameof(PaintEntity));
        ScopeMethod(typeof(Hull),"DrawSectionColors",nameof(PaintEntity));
        ScopeMethod(typeof(Character),"Draw",nameof(PaintEntity));
        ScopeMethod(typeof(Ragdoll),"Draw",nameof(PaintRagdoll));
        ScopeMethod(typeof(LightSource),"DrawSprite",nameof(PaintLight));
        ScopeMethod(typeof(LightSource),"DrawLightVolume",nameof(Volume));
        Hook(AccessTools.Method(typeof(LightManager),"RenderLightMap"),transpiler:nameof(RoomMaskCalls));
        Hook(AccessTools.Method(typeof(LightManager),"UpdateObstructVision"),transpiler:nameof(HeadPositionCalls));
        var convex=typeof(LightSource).Assembly.GetType("Barotrauma.Lights.ConvexHull",true)!;
        shadowOwner=AccessTools.FieldRefAccess<MapEntity>(convex,"<ParentEntity>k__BackingField");
        shadowPoints=AccessTools.FieldRefAccess<VertexPositionColor[]>(convex,"<ShadowVertices>k__BackingField");
        penumbraPoints=AccessTools.FieldRefAccess<VertexPositionTexture[]>(convex,"<PenumbraVertices>k__BackingField");
        shadowCount=AccessTools.FieldRefAccess<int>(convex,"<ShadowVertexCount>k__BackingField");
        penumbraCount=AccessTools.FieldRefAccess<int>(convex,"<PenumbraVertexCount>k__BackingField");
        Hook(AccessTools.Method(convex,"LosIntersects"),nameof(SightLine));
        Hook(AccessTools.Method(convex,"CalculateLosVertices"),nameof(ShadowOrigin),nameof(ShadowGeometry));
        Hook(AccessTools.PropertyGetter(typeof(LightSource),"WorldPosition"),post:nameof(LightWorld));
        Hook(AccessTools.PropertyGetter(typeof(Entity),"DrawPosition"),post:nameof(DrawEntity));
        Hook(AccessTools.PropertyGetter(typeof(Character),"DrawPosition"),post:nameof(DrawEntity));
        Hook(AccessTools.Method(typeof(Character),"UpdateLocalCursor"),post:nameof(Cursor));
        var batchItem=typeof(SpriteBatch).Assembly.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatchItem",true)!;
        var batcher=typeof(SpriteBatch).Assembly.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatcher",true)!;
        batchOf=AccessTools.FieldRefAccess<object>(typeof(SpriteBatch),"_batcher");
        entriesOf=AccessTools.FieldRefAccess<Array>(batcher,"_batchItemList");
        countOf=AccessTools.FieldRefAccess<int>(batcher,"_batchItemCount");
        tl=AccessTools.FieldRefAccess<VertexPositionColorTexture>(batchItem,"vertexTL");
        tr=AccessTools.FieldRefAccess<VertexPositionColorTexture>(batchItem,"vertexTR");
        bl=AccessTools.FieldRefAccess<VertexPositionColorTexture>(batchItem,"vertexBL");
        br=AccessTools.FieldRefAccess<VertexPositionColorTexture>(batchItem,"vertexBR");
        Hook(AccessTools.Method(batcher,"DrawBatch"),nameof(BeforeFlush));
        ScopeMethod(typeof(Item),"Draw",nameof(PaintEntity),new[]{typeof(SpriteBatch),typeof(bool),typeof(bool),typeof(Color?),typeof(float?),typeof(float?)});
        Hook(AccessTools.Method(typeof(Structure),"Draw",new[]{typeof(SpriteBatch),typeof(bool),typeof(bool),typeof(Effect)}),
            nameof(PaintEntity),final:nameof(EndPaint),transpiler:nameof(StructureFlushes));
        ScopeMethod(typeof(Limb),"Draw",nameof(PaintLimb),new[]{typeof(SpriteBatch),typeof(Camera),typeof(Color?),typeof(bool)});
        Hook(AccessTools.Method(typeof(DeformableSprite),"Draw"),nameof(Deformable));
        // WaterGeometry handles both the fallback mesh and spatial clipping, including a stationary hull.
        foreach (var type in new[]{typeof(MapEntity),typeof(Item),typeof(Structure),typeof(Hull)})
            if (AccessTools.DeclaredMethod(type,"IsVisible",new[]{typeof(Rectangle)}) is {} m) Hook(m,nameof(Cull),final:nameof(EndLocal));
        Hook(AccessTools.Method(typeof(Character),nameof(Character.DoVisibilityCheck),new[]{typeof(Camera)}),
            transpiler:nameof(VisibleLimbPositions));
        Hook(AccessTools.PropertyGetter(typeof(Submarine),nameof(Submarine.VisibleBorders)),post:nameof(VisibleShip));
    }
    private static IEnumerable<CodeInstruction> RoomMaskCalls(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var draw=AccessTools.Method(typeof(GUI),"DrawRectangle",new[]{typeof(SpriteBatch),typeof(Vector2),typeof(Vector2),typeof(Color),typeof(bool),typeof(float),typeof(float)});
        int index=original.GetMethodBody()!.LocalVariables.Single(v=>v.LocalType==typeof(KeyValuePair<Hull,Rectangle>)).LocalIndex;
        int count=0;
        foreach(var instruction in instructions)
        {
            if(!instruction.Calls(draw)){yield return instruction;continue;}
            count++;
            yield return CodeInstruction.LoadLocal(index,true).MoveLabelsFrom(instruction);
            yield return new CodeInstruction(OpCodes.Call,AccessTools.PropertyGetter(typeof(KeyValuePair<Hull,Rectangle>),"Key"));
            yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(HullRoll),nameof(RoomMask)));
        }
        if(count!=1)throw new MissingMethodException("Unexpected number of room light mask calls: "+count);
    }
    private static void RoomMask(SpriteBatch batch,Vector2 start,Vector2 size,Color color,bool filled,float depth,float thickness,Hull hull)
    {
        Scope(batch,hull.Submarine,out var state);
        try { GUI.DrawRectangle(batch,start,size,color,filled,depth,thickness); }
        finally { EndPaint(state); }
    }
    private static IEnumerable<CodeInstruction> HeadPositionCalls(IEnumerable<CodeInstruction> instructions)
    {
        var getter=AccessTools.PropertyGetter(typeof(PhysicsBody),"DrawPosition");
        int count=0;
        foreach(var ins in instructions)
        {
            if(ins.Calls(getter)){ins.opcode=OpCodes.Call;ins.operand=AccessTools.Method(typeof(HullRoll),nameof(HeadPosition));count++;}
            yield return ins;
        }
        if(count!=1)throw new MissingMethodException("Unexpected LOS head positions: "+count);
    }
    private static Vector2 HeadPosition(PhysicsBody body)
    {
        var p=body.DrawPosition;
        return TryFrame(body.Submarine,out var f,true)?f.RotateWorldPoint(p):p;
    }
    private static void SightLine(object __instance,ref Vector2 pos1,ref Vector2 pos2)
    {
        var sub=shadowOwner(__instance)?.Submarine;
        if(!TryFrame(sub,out var f,true))return;
        pos1=f.InteriorPoint(pos1+sub!.DrawPosition);pos2=f.InteriorPoint(pos2+sub.DrawPosition);
    }
    private static void ShadowOrigin(object __instance,ref Vector2 lightSourcePos)
    {
        var sub=shadowOwner(__instance)?.Submarine;
        if(TryFrame(sub,out var f,true))lightSourcePos=f.InteriorPoint(lightSourcePos+sub!.DrawPosition);
    }
    private static void ShadowGeometry(object __instance)
    {
        if(!TryFrame(shadowOwner(__instance)?.Submarine,out var f,true))return;
        for(int i=0;i<shadowCount(__instance);i++)Rotate(ref shadowPoints(__instance)[i].Position,f,false);
        for(int i=0;i<penumbraCount(__instance);i++)Rotate(ref penumbraPoints(__instance)[i].Position,f,false);
    }
    private static void LightWorld(LightSource __instance,ref Vector2 __result) => Correct(__instance.ParentSub,ref __result);
    private static void DrawEntity(Entity __instance,ref Vector2 __result)
    {
        if (!Local && TryFrame(__instance.Submarine,out var f,true)) __result=f.RotateWorldPoint(__result);
    }
    private static void Cursor(Character __instance,Camera cam)
    {
        if (TryFrame(__instance.AnimController?.CurrentHull?.Submarine,out var f,true))
            __instance.CursorPosition=f.ScreenToInterior(cam,PlayerInput.MousePosition);
    }
    private static IEnumerable<CodeInstruction> VisibleLimbPositions(IEnumerable<CodeInstruction> instructions)
    {
        var getter=AccessTools.PropertyGetter(typeof(PhysicsBody),"DrawPosition");
        int reads=0;
        foreach(var instruction in instructions)
        {
            if(instruction.Calls(getter))
            {
                reads++;
                instruction.opcode=OpCodes.Call;
                instruction.operand=AccessTools.Method(typeof(HullRoll),nameof(HeadPosition));
            }
            yield return instruction;
        }
        if(reads!=4)throw new MissingMethodException("Unexpected visibility probes: "+reads);
    }

    private static void VisibleShip(Submarine __instance,ref Rectangle __result)
    {
        if(!TryFrame(__instance,out var frame,true) || Local)return;
        var r=__result;
        var a=frame.WorldVector(new(r.Left,r.Y));var b=frame.WorldVector(new(r.Right,r.Y));
        var c=frame.WorldVector(new(r.Left,r.Y-r.Height));var d=frame.WorldVector(new(r.Right,r.Y-r.Height));
        var min=Vector2.Min(Vector2.Min(a,b),Vector2.Min(c,d));
        var max=Vector2.Max(Vector2.Max(a,b),Vector2.Max(c,d));
        int left=(int)MathF.Floor(min.X),top=(int)MathF.Ceiling(max.Y);
        __result=new(left,top,(int)MathF.Ceiling(max.X)-left,top-(int)MathF.Floor(min.Y));
    }

    private static void Cull(MapEntity __instance,ref Rectangle worldView,out bool __state)
    {
        __state=Local;
        if(Local || !TryFrame(__instance.Submarine,out var f,true))return;
        // Item.IsVisible compares against Entity.WorldPosition. Once the view
        // is in the interior chart the item must stay in the same chart.
        Local=true;
        var r=worldView;
        Vector2 a=f.UnrotateWorldPoint(new(r.Left,r.Y)), b=f.UnrotateWorldPoint(new(r.Right,r.Y)),
                c=f.UnrotateWorldPoint(new(r.Left,r.Y-r.Height)), d=f.UnrotateWorldPoint(new(r.Right,r.Y-r.Height));
        var min=Vector2.Min(Vector2.Min(a,b),Vector2.Min(c,d));
        var max=Vector2.Max(Vector2.Max(a,b),Vector2.Max(c,d));
        int left=(int)MathF.Floor(min.X), top=(int)MathF.Ceiling(max.Y);
        worldView=new(left,top,(int)MathF.Ceiling(max.X)-left,top-(int)MathF.Floor(min.Y));
    }
    private static void Rotate(ref Vector3 pos,VesselFrame f,bool yDown)
    {
        var p=f.RotateWorldPoint(new(pos.X,yDown?-pos.Y:pos.Y));
        pos.X=p.X;pos.Y=yDown?-p.Y:p.Y;
    }
    private static void Deformable(ref Vector3 pos,ref float rotate)
    {
        if(paint is not { } f) return;
        Rotate(ref pos,f,false); rotate-=f.Angle;
    }
    internal readonly record struct WaterStart(int Air,int Water);
    internal static void BeforeWater(EntityGrid entityGrid,WaterRenderer renderer,out WaterStart __state)
    {
        renderer.PositionInIndoorsBuffer.TryGetValue(entityGrid,out int water);
        __state=new(renderer.PositionInBuffer,water);
    }
    internal static void AfterWater(Hull __instance,Camera cam,EntityGrid entityGrid,WaterRenderer renderer,WaterStart __state)
    {
        if(!TryFrame(__instance.Submarine,out var f,true)) return;
        var transform=cam.Transform*Matrix.CreateOrthographic(GameMain.GraphicsWidth,GameMain.GraphicsHeight,-1,1)*.5f;
        for(int i=__state.Air;i<renderer.PositionInBuffer;i++)
        {
            ref var v=ref renderer.vertices[i];
            Rotate(ref v.Position,f,false);
            v.TextureCoordinate=Vector2.Transform(new(v.Position.X,-v.Position.Y),transform);
        }
        if(!renderer.PositionInIndoorsBuffer.TryGetValue(entityGrid,out int end) || !renderer.IndoorsVertices.TryGetValue(entityGrid,out var vertices)) return;
        for(int i=__state.Water;i<end;i++) Rotate(ref vertices[i].Position,f,false);
    }
}
