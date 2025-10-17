using System;
using System.Reflection;
using System.Collections.Generic;
using UnityEngine;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using HarmonyLib;
using CombatExtended;
using AchtungMod;

namespace CEMoveReload
{
    [StaticConstructorOnStartup]
    public class HarmonyPatches
    {
        static MethodInfo method_cleanupCurrentJob = typeof(Pawn_JobTracker).GetMethod("CleanupCurrentJob", BindingFlags.Instance | BindingFlags.NonPublic);

        static MethodInfo method_canPawnTakeOpportunisticJob = typeof(Pawn_JobTracker).GetMethod("CanPawnTakeOpportunisticJob", BindingFlags.Static | BindingFlags.NonPublic);

        static MethodInfo method_tryFindAndStartJob = typeof(Pawn_JobTracker).GetMethod("TryFindAndStartJob", BindingFlags.Instance | BindingFlags.NonPublic);

        static HarmonyPatches()
        {
            var harmony = new Harmony("nkm.ceMoveReload");
            harmony.Patch(AccessTools.Method(typeof(CombatExtended.JobDriver_Reload), "MakeNewToils"), null, new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Postfix_MakeNewToils")));
            harmony.Patch(AccessTools.Method(typeof(Pawn), "TicksPerMove"), new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Prefix_TicksPerMove")));
            harmony.Patch(AccessTools.Method(typeof(Pawn_PathFollower), "PatherArrived"),new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Prefix_PatherArrived")));
            harmony.Patch(AccessTools.Method(typeof(FloatMenuOptionProvider_DraftedMove), "PawnGotoAction"), new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Prefix_PawnGotoAction")));
            harmony.Patch(AccessTools.Method(typeof(Pawn_JobTracker), "EndCurrentJob"), new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Prefix_EndCurrentJob")));
            harmony.Patch(AccessTools.Method(typeof(SuppressionUtility), "GetRunForCoverJob"), null, new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Postfix_GetRunForCoverJob")));
            
            if (Compatibility.RunAndGun)
            {
                harmony.Patch(AccessTools.Method(typeof(Verb), "TryCastNextBurstShot"), new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Prefix_TryCastNextBurstShot")));
            }
            if (Compatibility.Achtung)
            {
                Type colonistType = AccessTools.TypeByName("AchtungMod.Colonist");
                if(colonistType != null)
                {
                    harmony.Patch(AccessTools.Method(colonistType, "OrderTo"), new HarmonyMethod(typeof(HarmonyPatches).GetMethod("Prefix_OrderTo")));
                }
            }
        }
        
        public static void Postfix_MakeNewToils(CombatExtended.JobDriver_Reload __instance, ref IEnumerable<Toil> __result)
        {
            List<Toil> result = new List<Toil>(__result);

            foreach (var toil in result)
            {
                if (toil.defaultCompleteMode == ToilCompleteMode.Delay)
                {
                    toil.initAction = null;
                    break;
                }
            }
            __result = result;
        }
        public static bool Prefix_TicksPerMove(Pawn __instance, ref float __result, bool diagonal)
        {
            if (__instance.CurJobDef != CE_JobDefOf.ReloadWeapon)
                return true;
            if (__instance.debugMaxMoveSpeed)
            {
                __result = 1f;
                return false;
            }

            float speed, weaponMass, carryWeight, penalty;

            speed = __instance.Downed && __instance.health.CanCrawl ?
                __instance.GetStatValue(StatDefOf.CrawlSpeed) :
                __instance.GetStatValue(StatDefOf.MoveSpeed);
            
            weaponMass = __instance.CurJob.targetB.Thing.GetStatValue(StatDefOf.Mass);
            carryWeight = Math.Max(0.0001f, MassUtility.Capacity(__instance)); // Prevent "Divide by zero" error
            penalty = Mathf.Clamp(weaponMass / (carryWeight/2f) * 100f, 0f, 100f);
            speed *= (100f - penalty) / 100f;

            if (RestraintsUtility.InRestraints(__instance))
            {
                speed *= 0.35f;
            }
            if (__instance.carryTracker?.CarriedThing?.def.category == ThingCategory.Pawn)
            {
                speed *= 0.6f;
            }

            float num2 = speed / 60f;
            if(num2 == 0f)
            {
                __result = 450f;
                return false;
            }

            float num3 = 1f / num2;
            if (__instance.Spawned && !__instance.Map.roofGrid.Roofed(__instance.Position))
            {
                num3 /= __instance.Map.weatherManager.CurMoveSpeedMultiplier;
            }

            if (diagonal)
            {
                num3 *= 1.41421f;
            }

            __result = Mathf.Clamp(num3, 1f, 450f);

            return false;
        }
        public static bool Prefix_PatherArrived(Pawn_PathFollower __instance, Pawn ___pawn)
        {
            if (___pawn?.jobs?.curJob?.def != CE_JobDefOf.ReloadWeapon)
                return true;

            var list = ___pawn.jobs.jobQueue;
            foreach(var jobQueue in list)
            {
                Job job = jobQueue.job;
                if(job.def == JobDefOf.Goto)
                {
                    var dest = job.targetA.Cell;
                    ___pawn.jobs.EndCurrentOrQueuedJob(job, JobCondition.Succeeded);
                    ___pawn.pather.StartPath(dest, PathEndMode.OnCell);
                    return false;
                }
            }
            
            return true;
        }
        public static bool Prefix_PawnGotoAction(IntVec3 clickCell, Pawn pawn, IntVec3 gotoLoc)
        {
            bool flag;
            if (pawn.Position == gotoLoc || (pawn.CurJobDef == JobDefOf.Goto && pawn.CurJob.targetA.Cell == gotoLoc))
            {
                flag = true;
            }
            else
            {
                Job job = JobMaker.MakeJob(JobDefOf.Goto, gotoLoc);
                if (pawn.Map.exitMapGrid.IsExitCell(clickCell))
                {
                    job.exitMapOnArrival = !pawn.IsColonyMech;
                }
                else if (!pawn.Map.IsPlayerHome && !pawn.Map.exitMapGrid.MapUsesExitGrid && CellRect.WholeMap(pawn.Map).IsOnEdge(clickCell, 3) && pawn.Map.Parent.GetComponent<FormCaravanComp>() != null && MessagesRepeatAvoider.MessageShowAllowed("MessagePlayerTriedToLeaveMapViaExitGrid-" + pawn.Map.uniqueID, 60f))
                {
                    if (pawn.Map.Parent.GetComponent<FormCaravanComp>().CanFormOrReformCaravanNow)
                    {
                        Messages.Message("MessagePlayerTriedToLeaveMapViaExitGrid_CanReform".Translate(), pawn.Map.Parent, MessageTypeDefOf.RejectInput, historical: false);
                    }
                    else
                    {
                        Messages.Message("MessagePlayerTriedToLeaveMapViaExitGrid_CantReform".Translate(), pawn.Map.Parent, MessageTypeDefOf.RejectInput, historical: false);
                    }
                }
                if(pawn.CurJobDef == CE_JobDefOf.ReloadWeapon)
                {
                    if (pawn.Map.reachability.CanReach(pawn.Position, gotoLoc, PathEndMode.OnCell, TraverseParms.For(TraverseMode.PassDoors)))
                    {
                        flag = true;
                        if (KeyBindingDefOf.QueueOrder.IsDownEvent)
                        {
                            PlayerKnowledgeDatabase.KnowledgeDemonstrated(ConceptDefOf.QueueOrders, KnowledgeAmount.NoteTaught);
                            if (job.TryMakePreToilReservations(pawn, errorOnFailed: true))
                            {
                                pawn.jobs.jobQueue.EnqueueLast(job, JobTag.Misc);
                            }
                        }
                        else
                        {
                            pawn.jobs.ClearQueuedJobs();
                            pawn.jobs.jobQueue.EnqueueFirst(job, JobTag.Misc);
                            pawn.pather.StartPath(gotoLoc, PathEndMode.OnCell);
                        }
                    }
                    else
                        flag = false;
                }
                else
                    flag = pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            }

            if (flag)
            {
                FleckMaker.Static(gotoLoc, pawn.Map, FleckDefOf.FeedbackGoto);
            }

            return false;
        }
        public static bool Prefix_EndCurrentJob(Pawn_JobTracker __instance, JobCondition condition, bool startNewJob, bool canReturnToPool, Pawn ___pawn)
        {
            if (__instance?.curJob?.def != CE_JobDefOf.ReloadWeapon || condition != JobCondition.Succeeded)
                return true;

            var curJob = __instance.curJob;
            var curDriver = __instance.curDriver;

            JobDef jobDef = ((curJob != null) ? curJob.def : null);
            Job job = curDriver?.GetFinalizerJob(condition);
            if (job != null && curJob != null)
            {
                job.playerForced = curJob.playerForced;
            }

            bool? carryThingAfterJobOverride = null;
            if (startNewJob && job != null)
            {
                carryThingAfterJobOverride = true;
            }

            method_cleanupCurrentJob.Invoke(__instance, new object[] { condition, true, true, canReturnToPool, carryThingAfterJobOverride });
            if (!startNewJob)
            {
                return false;
            }

            if (job != null && (bool)method_canPawnTakeOpportunisticJob.Invoke(__instance, new object[] { ___pawn }))
            {
                __instance.StartJob(job, JobCondition.None, null, resumeCurJobAfterwards: false, cancelBusyStances: true, null, null, fromQueue: false, canReturnCurJobToPool: false, true);
                return false;
            }

            if (condition == JobCondition.Succeeded && jobDef != null && jobDef != JobDefOf.Wait_MaintainPosture && jobDef != JobDefOf.Goto)
            {
                Pawn_PathFollower pather = ___pawn.pather;
                if (pather != null && !pather.Moving)
                {
                    __instance.StartJob(JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture, 1), JobCondition.None, null, resumeCurJobAfterwards: false, cancelBusyStances: false, null, null, fromQueue: false, canReturnCurJobToPool: false, null, continueSleeping: false, addToJobsThisTick: false);
                    return false;
                }
                else if(pather != null && pather.Moving) 
                {
                    __instance.StartJob(JobMaker.MakeJob(JobDefOf.Goto, pather.Destination.Cell), JobCondition.None, null, false, false);
                    return false;
                }
            }
            method_tryFindAndStartJob.Invoke(__instance, new object[] { });

            return false;
        }
        public static bool Prefix_TryCastNextBurstShot(Verb __instance)
        {
            if (!Compatibility.RunAndGun)
                return true;
            Pawn pawn = __instance.CasterPawn;
            var comp = pawn?.equipment?.Primary?.GetComp<CompAmmoUser>();
            if (comp == null)
                return true;

            if(pawn.pather.Moving && !comp.CanBeFiredNow)
            {
                comp.TryStartReload();
                return false;
            }
            return true;
        }
        public static void Postfix_GetRunForCoverJob(Pawn pawn, ref Job __result)
        {
            if (__result?.def != CE_JobDefOf.RunForCover)
                return;

            bool isMoving = pawn?.pather?.Moving ?? false;
            bool isReloading = pawn.CurJobDef == CE_JobDefOf.ReloadWeapon;
            
            if (isMoving && isReloading)
            {
                __result = null;
            }
        }
        #region Achtung
        public static bool Prefix_OrderTo(object __instance, Vector3 pos)
        {
            Colonist colonist = __instance as Colonist;
            if (colonist?.pawn?.CurJobDef != CE_JobDefOf.ReloadWeapon)
                return true;

            IntVec3 intVec = colonist.UpdateOrderPos(pos);
            if ((intVec.IsValid && !colonist.lastOrder.IsValid) || colonist.lastOrder != intVec)
            {
                colonist.lastOrder = intVec;
                OrderTo(colonist.pawn, intVec.x, intVec.z);
            }
            
            return false;
        }
        static void OrderTo(Pawn pawn, int x, int z)
        {
            IntVec3 intVec = new IntVec3(x, 0, z);
            Job job = JobMaker.MakeJob(JobDefOf.Goto, intVec);
            job.playerForced = true;
            job.collideWithPawns = false;
            if (pawn.Map.exitMapGrid.IsExitCell(intVec))
            {
                job.exitMapOnArrival = true;
            }

            Pawn_JobTracker jobs = pawn.jobs;
            if (jobs != null && jobs.IsCurrentJobPlayerInterruptible())
            {
                if (KeyBindingDefOf.QueueOrder.IsDownEvent && pawn.pather.Moving)
                {
                    PlayerKnowledgeDatabase.KnowledgeDemonstrated(ConceptDefOf.QueueOrders, KnowledgeAmount.NoteTaught);
                    if (job.TryMakePreToilReservations(pawn, errorOnFailed: true))
                    {
                        pawn.jobs.jobQueue.EnqueueLast(job, JobTag.Misc);
                    }
                }
                else
                {
                    pawn.jobs.ClearQueuedJobs();
                    pawn.pather.StartPath(intVec, PathEndMode.OnCell);
                }
            }
        }
        #endregion
    }
}