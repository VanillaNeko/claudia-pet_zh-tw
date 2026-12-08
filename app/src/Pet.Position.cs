namespace Claudia
{
    sealed partial class Pet
    {
        // ---------------- 位置 ----------------
        // 視窗模式記離 Claude 視窗右下角多遠，桌面模式記螢幕上的位置（都按物理畫素），具體見 Pet.Follow.cs
        void RestorePosition() => PlaceHome();
        void SavePosition() { if (desktopMode) SaveDeskPosition(); else SaveFollowOffsets(); }
    }
}
