using PaintDotNet.Effects;
using ScanTailor.Core.Levels;

namespace ScanTailorPdnEffect;

public sealed class LevelsConfigToken : EffectConfigToken
{
    public bool Initialized { get; set; }
    public LevelsPresetCategory ActiveCategory { get; set; } = LevelsPresetCategory.Text;
    public LevelsSettings Settings { get; set; } = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Text);

    public LevelsConfigToken()
    {
    }

    private LevelsConfigToken(LevelsConfigToken copyMe)
        : base(copyMe)
    {
        Initialized = copyMe.Initialized;
        ActiveCategory = copyMe.ActiveCategory;
        Settings = copyMe.Settings.Sanitize();
    }

    public override object Clone() => new LevelsConfigToken(this);
}
