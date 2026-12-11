using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

public class ElectricityWorkarounds : IModApi
{

    // ####################################################################
    // ####################################################################

    public void InitMod(Mod mod)
    {
        Log.Out("OCB Harmony Patch: " + GetType().ToString());
        Harmony harmony = new Harmony(GetType().ToString());
        harmony.PatchAll(Assembly.GetExecutingAssembly());
    }

    // ####################################################################
    // Don't count down power duration if trigger is still active
    // Only count down after the trigger has been deactivated
    // ####################################################################

    public static float GetTimeByDuration(PowerTrigger.TriggerPowerDurationTypes duration)
    {
        switch (duration)
        {
            case PowerTrigger.TriggerPowerDurationTypes.Always: return -1;
            case PowerTrigger.TriggerPowerDurationTypes.Triggered: return 0.0f;
            case PowerTrigger.TriggerPowerDurationTypes.OneSecond: return 1f;
            case PowerTrigger.TriggerPowerDurationTypes.TwoSecond: return 2f;
            case PowerTrigger.TriggerPowerDurationTypes.ThreeSecond: return 3f;
            case PowerTrigger.TriggerPowerDurationTypes.FourSecond: return 4f;
            case PowerTrigger.TriggerPowerDurationTypes.FiveSecond: return 5f;
            case PowerTrigger.TriggerPowerDurationTypes.SixSecond: return 6f;
            case PowerTrigger.TriggerPowerDurationTypes.SevenSecond: return 7f;
            case PowerTrigger.TriggerPowerDurationTypes.EightSecond: return 8f;
            case PowerTrigger.TriggerPowerDurationTypes.NineSecond: return 9f;
            case PowerTrigger.TriggerPowerDurationTypes.TenSecond: return 10f;
            case PowerTrigger.TriggerPowerDurationTypes.FifteenSecond: return 15f;
            case PowerTrigger.TriggerPowerDurationTypes.ThirtySecond: return 30f;
            case PowerTrigger.TriggerPowerDurationTypes.FourtyFiveSecond: return 45f;
            case PowerTrigger.TriggerPowerDurationTypes.OneMinute: return 60f;
            case PowerTrigger.TriggerPowerDurationTypes.FiveMinute: return 300f;
            case PowerTrigger.TriggerPowerDurationTypes.TenMinute: return 600f;
            case PowerTrigger.TriggerPowerDurationTypes.ThirtyMinute: return 1800f;
            case PowerTrigger.TriggerPowerDurationTypes.SixtyMinute: return 3600f;
        }
        return -1;
    }

    [HarmonyPatch(typeof(PowerTrigger), nameof(PowerTrigger.IsTriggered), MethodType.Setter)]
    public class PowerTrigger_SetIsTriggered
    {
        static void Postfix(PowerTrigger __instance)
        {
            if (__instance.delayStartTime != -1f) return;
            // Don't apply the new behavior to real switches
            if (__instance.TriggerType == PowerTrigger.TriggerTypes.Switch) return;
            if (!__instance.isTriggered) return;
            __instance.isActive = true;
            __instance.lastPowerTime = Time.time;
            __instance.powerTime = GetTimeByDuration(
                __instance.TriggerPowerDuration);
        }
    }

    // ####################################################################
    // Don't forcefully remove children if one trigger goes inactive
    // Some child might be another trigger, forming a trigger group,
    // thus if one sub-triggers is active, children stay connected.
    // If any of my parents belonging to my trigger group is active, nothing changed
    // Disconnect all end points that have no active child trigger in their group
    // ####################################################################

    // Check if `child` belongs to the same trigger group as `trigger`
    // Note: changing this implementation alone will probably not change
    // the whole trigger group logic accross the whole game (needs testing)
    public static bool IsSameTriggerGroup(PowerTrigger trigger, PowerTrigger child)
    {
        return child.TriggerType != PowerTrigger.TriggerTypes.Switch
            && trigger.PowerItemType != PowerItem.PowerItemTypes.Timer;
    }

    // Reset parent trigger flags until we find another active child
    // Goes down the whole tree of triggers until one is active itself
    public static void ResetTriggeredByParent(PowerTrigger trigger)
    {
        for (int index = 0; index < trigger.Children.Count; ++index)
        {
            if (trigger.Children[index] is PowerTrigger child)
            {
                child.SetTriggeredByParent(false);
                // If child is still active, it means it is now
                // active on it's own (e.g. `isActive` is true).
                if (!child.IsActive) ResetTriggeredByParent(child);
            }
        }
    }

    [HarmonyPatch(typeof(PowerTrigger), nameof(PowerTrigger.HandleDisconnectChildren))]
    public class PowerTrigger_HandleDisconnectChildren
    {
        static bool Prefix(PowerTrigger __instance)
        {
            // Let the world know that we are no longer active
            // Otherwise the new state will not be persisted
            if (__instance.TileEntity is TileEntityPoweredTrigger te)
            {
                te.Activate(te.IsPowered, te.IsTriggered);
                te.SetModified();
            }

            // Abort now if I'm also parent triggered
            if (__instance.parentTriggered) return false;

            // Reset all parent triggers on children
            // Stops until a child is active itself
            ResetTriggeredByParent(__instance);

            HashSet<PowerItem> disconnects = new HashSet<PowerItem>();
            HashSet<PowerItem> visited = new HashSet<PowerItem>();
            Queue<PowerTrigger> queue = new Queue<PowerTrigger>();
            visited.Add(__instance);
            queue.Enqueue(__instance);
            while (queue.Count > 0)
            {
                PowerItem child = queue.Dequeue();
                for (int i = 0; i < child.Children.Count; ++i)
                {
                    // Check if child is another power trigger
                    if (child.Children[i] is PowerTrigger trigger)
                    {
                        // Check if child trigger is in the same group
                        if (IsSameTriggerGroup(__instance, trigger))
                        {
                            // If child trigger is active the whole group
                            // downstream is active, so skip it completely
                            if (trigger.IsActive) continue;
                            // Otherwise check new child trigger
                            if (visited.Add(trigger)) queue.Enqueue(trigger);
                        }
                        else
                        {
                            // Child has broken the group
                            disconnects.Add(trigger);
                        }
                    }
                    // Otherwise group is broken
                    else
                    {
                        disconnects.Add(child.Children[i]);
                    }
                }
            }

            foreach (PowerItem item in disconnects)
            {
                // item.HandlePowerUpdate(false);
                if (item is PowerTrigger trigger)
                {
                    trigger.HandleDisconnectChildren();
                }
                else
                {
                    item.HandleDisconnect();
                }
            }

            return false;
        }
    }

    // ####################################################################
    // Pressure plates, trip wires and motion sensors exhibit a strange behavior
    // when duration is set to `triggered` with a `startDelay`. If a target is
    // standing on the plate/wire, the power should go on after the delay and
    // once the target steps of the plate/wire, it should stay on for the whole
    // duration; in case of `triggered` it should instantly turn off. If the
    // target steps off the plate/write before the delay has passed, power
    // would still be turned on after the delay, but never turned off...
    // ####################################################################

    [HarmonyPatch(typeof(PowerTrigger), nameof(PowerTrigger.CachedUpdateCall))]
    public class PowerTrigger_CachedUpdateCall
    {
        static void Prefix(PowerTrigger __instance)
        {
            // Check if trigger is being deactivated and if trigger duration is set to `triggered` (instant on/off)
            // In that case it doesn't make sense to wait for the start delay, since it should instantly turn off again
            // Unfortunately in the original game this edge-cause would cause the power to be on permanently (this fixes it).
            if (!__instance.isTriggered && __instance.TriggerPowerDuration == PowerTrigger.TriggerPowerDurationTypes.Triggered)
            {
                __instance.delayStartTime = -1f;
            }
        }
    }

    // ####################################################################
    // ####################################################################

    static bool PM_Loaded = false;
    static bool PM_PreserveRecoveryBackup = false;

    [HarmonyPatch(typeof(PowerManager))]
    [HarmonyPatch(MethodType.Constructor)]
    public class PowerManager_CTOR
    {
        static void Prefix()
        {
            PM_Loaded = false;
            PM_PreserveRecoveryBackup = false;
        }
    }

    [HarmonyPatch(typeof(PowerManager), nameof(PowerManager.LoadPowerManager))]
    public class PowerManager_LoadPowerManager
    {
        static void ClearNodes(List<PowerItem> circuits, List<PowerSource> sources,
            List<PowerTrigger> triggers, Dictionary<Vector3i, PowerItem> items)
        {
            circuits.Clear();
            sources.Clear();
            triggers.Clear();
            items.Clear();
        }

        static void ReadFile(PowerManager manager, string path)
        {
            using (Stream stream = SdFile.OpenRead(path))
            using (PooledBinaryReader reader = MemoryPools.poolBinaryReader.AllocSync(false))
            {
                reader.SetBaseStream(stream);
                manager.Read(reader);
            }
        }

        static bool Prefix(PowerManager __instance, List<PowerItem> ___Circuits,
            List<PowerSource> ___PowerSources, List<PowerTrigger> ___PowerTriggers,
            Dictionary<Vector3i, PowerItem> ___PowerItemDictionary)
        {
            PM_Loaded = false;
            PM_PreserveRecoveryBackup = false;
            string path = string.Format("{0}/{1}", GameIO.GetSaveGameDir(), "power.dat");
            string backup = string.Format("{0}/{1}", GameIO.GetSaveGameDir(), "power.dat.bak");
            bool primaryExists = SdFile.Exists(path);
            bool backupExists = SdFile.Exists(backup);
            if (!primaryExists && !backupExists)
            {
                PM_Loaded = true;
                return false;
            }

            ClearNodes(___Circuits, ___PowerSources, ___PowerTriggers, ___PowerItemDictionary);
            Exception primaryError = null;
            if (primaryExists)
            {
                try
                {
                    ReadFile(__instance, path);
                }
                catch (Exception error)
                {
                    primaryError = error;
                    Log.Warning("Failed to load power.dat: {0}", error);
                    ClearNodes(___Circuits, ___PowerSources, ___PowerTriggers, ___PowerItemDictionary);
                }
            }

            if (primaryError != null || !primaryExists)
            {
                if (!backupExists)
                {
                    if (primaryError != null)
                    {
                        Log.Error("Power manager backup is missing; refusing to overwrite the failed save");
                        throw new InvalidDataException("Failed to load power.dat and no backup is available", primaryError);
                    }
                    PM_Loaded = true;
                    return false;
                }
                try
                {
                    Log.Warning("Attempting to recover the power manager from power.dat.bak");
                    ReadFile(__instance, backup);
                    PM_PreserveRecoveryBackup = true;
                }
                catch (Exception backupError)
                {
                    ClearNodes(___Circuits, ___PowerSources, ___PowerTriggers, ___PowerItemDictionary);
                    Log.Error("Failed to load power manager backup; refusing to overwrite either save");
                    if (primaryError != null)
                    {
                        throw new InvalidDataException("Failed to load power.dat and its backup",
                            new AggregateException(primaryError, backupError));
                    }
                    throw new InvalidDataException("Failed to load power.dat.bak",
                        backupError);
                }
            }
            PM_Loaded = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(PowerManager))]
    [HarmonyPatch("SavePowerManager")]
    public class PowerManager_SavePowerManager
    {
        static bool Prefix()
        {
            if (PM_Loaded) return true;
            Log.Warning("Power manager was not loaded; refusing to save its state");
            return false;
        }
    }

    [HarmonyPatch(typeof(PowerManager), nameof(PowerManager.savePowerDataThreaded))]
    public class PowerManager_savePowerDataThreaded
    {
        static bool Prefix(ThreadManager.ThreadInfo _threadInfo, ref int __result)
        {
            if (!PM_PreserveRecoveryBackup) return true;
            PooledExpandableMemoryStream stream = (PooledExpandableMemoryStream)_threadInfo.parameter;
            try
            {
                stream.Position = 0;
                string path = string.Format("{0}/{1}", GameIO.GetSaveGameDir(), "power.dat");
                StreamUtils.WriteStreamToFile(stream, path);
                PM_PreserveRecoveryBackup = false;
                __result = -1;
                return false;
            }
            finally
            {
                MemoryPools.poolMemoryStream.FreeSync(stream);
            }
        }
    }

    // ####################################################################
    // ####################################################################

}
