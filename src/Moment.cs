using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// Watches what is going on around one player or one mimic and writes it into a diary, a few times per second.
    /// Players are watched on their own PC, mimics on the host.
    /// </summary>
    internal class Moment
    {
        private const float Interval = 0.2f, Company = 14f, Earshot = 12f;

        internal readonly Diary Diary = new Diary();
        /// <summary>The last seconds are "before", this moment is "during".</summary>
        internal Scene Now
        {
            get
            {
                var scene = Diary.Cut(Time.time - Interval, Time.time);
                scene.During |= _pulse; // not in the diary yet
                return scene;
            }
        }

        private float _next, _companySince = -999f, _aloneSince = -999f;
        private int _health = -1, _jumps, _dead = -1;
        private bool _carried, _together;
        private Cue _pulse;

        internal void Clear()
        {
            Diary.Clear();
            _health = _dead = -1;
            _pulse = Cue.None;
            _together = false;
            _aloneSince = _companySince = Time.time;
        }

        /// <summary>Something that is over at once.</summary>
        internal void Pulse(Cue cue) => _pulse |= cue;

        /// <summary>The local player.</summary>
        internal void Watch(PlayerAvatar me)
        {
            int health = me.playerHealth ? me.playerHealth.health : -1;
            if (_health >= 0 && health < _health) Pulse(Cue.Hurt);
            _health = health;
            if (Time.time < _next) return;
            var cues = Cue.None;
            if (me.isCrouching || me.isCrawling) cues |= Cue.Crouch;
            else if (me.flashlightController && !me.flashlightController.LightActive) cues |= Cue.Dark;
            if (me.isSprinting) cues |= Cue.Run;
            if (health > 0 && health <= 30) cues |= Cue.Weak;
            if (me.RoomVolumeCheck && me.RoomVolumeCheck.inTruck) cues |= Cue.Truck;
            if (me.RoomVolumeCheck && me.RoomVolumeCheck.inExtractionPoint) cues |= Cue.Extraction;
            var thing = me.physGrabber && me.physGrabber.grabbed ? me.physGrabber.grabbedPhysGrabObject : null;
            Write(me.transform.position, cues, thing, me, null);
        }

        /// <summary>Host only: a disguised mimic.</summary>
        internal void Watch(Mimic mimic, Enemy enemy, bool crouching, bool dark, bool running, int jumps, PhysGrabObject thing)
        {
            if (jumps != _jumps) Pulse(Cue.Jump);
            _jumps = jumps;
            if (Time.time < _next) return;
            var cues = (crouching ? Cue.Crouch : dark ? Cue.Dark : Cue.None) | (running ? Cue.Run : Cue.None);
            var at = mimic.transform.position;
            var truck = LevelGenerator.Instance ? LevelGenerator.Instance.LevelPathTruck : null;
            if (truck && Vector3.Distance(truck.transform.position, at) < 7f) cues |= Cue.Truck;
            Write(at, cues, thing, null, enemy);
        }

        private void Write(Vector3 at, Cue cues, PhysGrabObject held, PlayerAvatar self, Enemy selfEnemy)
        {
            _next = Time.time + Interval;
            var thing = held ? held.GetComponent<ValuableObject>() : null;
            if (thing) cues |= _carried ? Cue.Carry : Cue.Carry | Cue.Grab;
            _carried = thing;

            bool together = false;
            int dead = 0;
            foreach (var other in GameDirector.instance.PlayerList)
            {
                if (!other || other == self) continue;
                if (other.isDisabled) { dead++; continue; }
                float distance = Vector3.Distance(other.transform.position, at);
                if (distance > Company) continue;
                together = true;
                if (distance < Earshot && Talks(other)) cues |= Cue.Voices;
                if (other.playerHealth && other.playerHealth.health <= 30) cues |= Cue.WeakFriend;
            }
            // To a player a disguised mimic is a teammate like any other.
            if (self && Mimic.DisguisedNear(at, Company)) { together = true; if (Mimic.VoiceNear(at, Earshot)) cues |= Cue.Voices; }
            if (_dead >= 0 && dead > _dead) cues |= Cue.Fell;
            _dead = dead;

            if (together != _together)
            {
                // Somebody who steps round a corner and back has not been met again.
                if (together) { if (Time.time - _aloneSince > 8f) cues |= Cue.Met; _companySince = Time.time; }
                else { if (Time.time - _companySince > 8f) cues |= Cue.Parted; _aloneSince = Time.time; }
                _together = together;
            }
            cues |= together ? Cue.Together : Cue.Alone;

            var monster = MonsterNear(at, selfEnemy);
            if (monster) cues |= Cue.Monster;
            if (SomethingBroke(at)) cues |= Cue.Broke;
            Diary.Note(Time.time, cues | _pulse, monster ? Scene.Kind(monster.enemyName) : 0, thing ? Scene.Kind(thing.name.Replace("(Clone)", "")) : 0);
            _pulse = Cue.None;
        }

        private static bool Talks(PlayerAvatar player) => player.voiceChatFetched && player.voiceChat && player.voiceChat.isTalking;

        /// <summary>Actor numbers of the living players who can hear something said here.</summary>
        internal static int[] Listeners(Vector3 at, PlayerAvatar except = null) => GameDirector.instance.PlayerList
            .Where(p => p && p != except && !p.isDisabled && p.photonView && Vector3.Distance(p.transform.position, at) < 18f).Select(p => p.photonView.OwnerActorNr).ToArray();

        internal static EnemyParent MonsterNear(Vector3 at, Enemy except = null)
        {
            foreach (var other in EnemyDirector.instance.enemiesSpawned)
            {
                if (!other || !other.Spawned || !other.Enemy || other.Enemy == except) continue;
                // To everybody else a disguised mimic is a teammate, so nobody runs from it.
                if (other.Enemy.TryGetComponent(out Mimic mimic) && mimic.Disguised) continue;
                if (!other.Enemy.CenterTransform) continue;
                var there = other.Enemy.CenterTransform.position;
                float distance = Vector3.Distance(there, at);
                // Nobody shouts "monster" because of one behind a wall that they do not know about.
                if (distance < 10f && (distance < 3f || !Physics.Linecast(at + Vector3.up * 1.2f, there, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore))) return other;
            }
            return null;
        }

        internal static bool SomethingBroke(Vector3 at) =>
            Time.time - WorldEvents.LastBreakTime < 2f && Vector3.Distance(WorldEvents.LastBreak, at) < 10f;

        internal static bool CarriesLoot(PlayerAvatar player) =>
            player.physGrabber && player.physGrabber.grabbed && player.physGrabber.grabbedPhysGrabObject &&
            player.physGrabber.grabbedPhysGrabObject.GetComponent<ValuableObject>();
    }
}
