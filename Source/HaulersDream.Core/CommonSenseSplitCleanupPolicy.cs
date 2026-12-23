using System;

namespace HaulersDream.Core
{
    /// <summary>
    /// Pure recognition rule for Common Sense's supported SplitOff ingredient-cleanup callback. The 1.6 build
    /// declared that patch directly under CommonSense; the 1.7 build moved the same patch under CommonSense.Patches.
    /// Both exact types are supported; no broader foreign callback is.
    /// </summary>
    public static class CommonSenseSplitCleanupPolicy
    {
        public static bool IsSupportedCleanupType(string declaringTypeFullName, string assemblyName)
        {
            if (!string.Equals(assemblyName, "CommonSense", StringComparison.Ordinal)) return false;
            return string.Equals(declaringTypeFullName, "CommonSense.Thing_SplitOff_CommonSensePatch", StringComparison.Ordinal)
                || string.Equals(declaringTypeFullName, "CommonSense.Patches.Thing_SplitOff_CommonSensePatch", StringComparison.Ordinal);
        }
    }
}
