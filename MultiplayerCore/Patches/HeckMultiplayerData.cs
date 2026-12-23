using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace MultiplayerCore.Patches
{
    // Heck 1.8.4 on 1.47.0 accepts the loaded map but passes null to its base
    // constructor. This only surfaces when Heck applies custom play settings.
    internal static class HeckMultiplayerData
    {
        internal static void Install(Harmony harmony)
        {
            var heck = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Heck");
            if (heck == null) return;
            try
            {
                var type = heck.GetType("Heck.PlayView.StartMultiplayerLevelParameters");
                if (type?.BaseType?.FullName != "Heck.PlayView.StartStandardLevelParameters") return;
                var ctor = type.GetConstructors().FirstOrDefault(c =>
                {
                    var args = c.GetParameters();
                    return args.Length == 14 && args[3].ParameterType == typeof(IBeatmapLevelData);
                });
                if (ctor != null)
                    harmony.Patch(ctor, transpiler: new HarmonyMethod(typeof(HeckMultiplayerData), nameof(ForwardData)));
            }
            catch (Exception ex)
            {
                Plugin.Logger.Warn($"Optional Heck compatibility patch unavailable ({ex.GetType().Name})");
            }
        }

        private static IEnumerable<CodeInstruction> ForwardData(IEnumerable<CodeInstruction> instructions)
        {
            var il = instructions.ToList();
            for (int i = 1; i < il.Count; i++)
            {
                if (il[i].opcode != OpCodes.Call || il[i].operand is not ConstructorInfo ctor ||
                    ctor.DeclaringType?.FullName != "Heck.PlayView.StartStandardLevelParameters" ||
                    ctor.GetParameters().LastOrDefault()?.ParameterType != typeof(IBeatmapLevelData) ||
                    il[i-1].opcode != OpCodes.Ldnull) continue;
                // Preserve null for spectators and pass the original argument for players.
                il[i-1].opcode = OpCodes.Ldarg_S;
                il[i-1].operand = (byte)4;
                Plugin.Logger.Info("Forwarding multiplayer beatmap data in Heck");
                break;
            }
            return il;
        }
    }
}
