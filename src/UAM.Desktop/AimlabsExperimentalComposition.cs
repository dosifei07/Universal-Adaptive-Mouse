using UAM.AimlabsExperimental;
using UAM.Application;

namespace UAM.Desktop;

/// <summary>
/// The single composition seam for the Aimlabs experimental module.
///
/// To remove Aimlabs when the permission response is negative, delete the
/// UAM.AimlabsExperimental project reference and replace
/// <see cref="Create"/>'s body with
/// <c>new DisabledAimlabsExperimentalModule(storeFactory)</c>. No other
/// production call site needs to change.
/// </summary>
internal static class AimlabsExperimentalComposition
{
    public static IAimlabsExperimentalModule Create(
        IExperimentalModeService experimentalMode,
        TrainingStoreFactory storeFactory)
    {
        return AimlabsExperimentalModule.Create(
            experimentalMode,
            storeFactory);
    }
}
