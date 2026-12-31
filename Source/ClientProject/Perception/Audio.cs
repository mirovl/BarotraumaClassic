using System;
using System.IO;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Perception;

internal static partial class Mind
{
    // Private OggSound instances, never borrow channels from an item or alarm.
    // The local session owns at most one channel. No changes to the mixer.
    private static readonly Dictionary<string,Sound> samples=new();
    private static SoundChannel? channel;
    private static Sight? pending;
    private static float quiet,remaining;
    private static Vector2 lastSound;
    private static void ResetAudio()
    {
        pending=null;
        channel?.Dispose();channel=null;
        foreach(var sound in samples.Values)if(!sound.Disposed)sound.Dispose();
        samples.Clear();quiet=remaining=0;
    }
    private static void UpdateSound(float dt)
    {
        quiet=Math.Max(0,quiet-dt);
        if(pending is {} waiting){
            pending=null;
            if(waiting.Age<1.35f && slots[(int)waiting.Event.Lane]==waiting)Cue(waiting);
        }
        if(channel!=null && ((remaining-=dt)<=0 || !channel.IsPlaying)){
            channel.Dispose();channel=null;
        }
    }
    private static void Cue(Sight s)
    {
        if(channel!=null || pending!=null || quiet>0 || viewer==null || GameMain.SoundManager==null)return;
        if(s.Room!=null && s.Room.FireSources.Count>0 && s.Kind!=Vision.Breath)return;
        var path=s.Kind switch {
            Vision.Steps=>"Sounds/Footsteps/Metal/FootstepMetal2.ogg",
            Vision.Knock=>"Sounds/Impact/MetalImpactLight3.ogg",
            Vision.Creak=>"Sounds/Hull/Hull2.ogg",
            Vision.Inhale=>"Items/Diving/DivingSuitLoop1.ogg",
            Vision.Wake=>"Sounds/Water/Splash2.ogg",
            Vision.Beep=>"Sounds/UI/UImsg.ogg",
            Vision.Breath=>"Sounds/HUMAN_chokeMale1.ogg",
            Vision.Bleed=>"Sounds/Water/Splash0.ogg",
            Vision.Burn=>"Sounds/FireSmall.ogg",
            _=>"Sounds/HeartbeatDiastole2.ogg"
        };
        try{
            string file=Path.Combine("Content",path);
            if(!samples.TryGetValue(path,out var audio) || audio.Disposed){
                if(!File.Exists(file))return;
                audio=GameMain.SoundManager.LoadSound(file,false);
                if(audio==null)return;
                samples[path]=audio;
            }
            // The async Vorbis loader invalidates early channels when it
            // publishes decoded buffers. Retry only for the same live sight.
            if(audio.Loading){pending=s;return;}
            float side=s.Event.Seed>.5f?1:-1;
            var at=viewer.WorldPosition;
            Hull? room=s.Room;
            if(s.Kind==Vision.Wake){at=OutsidePosition(s);room=null;}
            else if(s.Kind==Vision.Steps && room!=null)at=World(room,room.Position);
            else if(s.Event.Lane==Track.Audio && room!=null){
                var p=room.Position+new Vector2(side*room.Rect.Width*.34f,room.Rect.Height*.18f);
                at=World(room,p);
            }else at.X+=side*24;
            float loudness=(Gentle?.15f:.22f)*s.Event.Intensity*(viewer.AnimController.InWater?.78f:1);
            lastSound=at;
            channel=SoundPlayer.PlaySound(audio,at,loudness,1050f,.88f+.13f*s.Event.Seed,room);
            remaining=s.Kind==Vision.Inhale?2.45f:s.Kind==Vision.Burn?.85f:1.75f;
            quiet=12;
        }catch(Exception e){Core.LegacyLogger.Warning("Perception audio skipped "+e.GetBaseException().Message);}
    }
}