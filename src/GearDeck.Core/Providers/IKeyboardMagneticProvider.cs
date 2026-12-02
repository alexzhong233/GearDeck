using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>支持磁轴（Hall Effect）触发行程、单键 RT 与成组 RT 读写适配的键盘提供器契约。</summary>
public interface IKeyboardMagneticProvider : ITunablePeripheralProvider
{
    KeyboardMagneticCapabilities? QueryMagneticCapabilities(string deviceId);

    DeviceTuningResult ApplyMagneticProfile(
        string deviceId,
        MagneticRtProfile profile,
        KeyboardLayoutDescriptor layout);
}
