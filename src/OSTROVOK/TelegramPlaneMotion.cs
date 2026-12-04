namespace DesktopIsland;

public partial class MainWindow
{
    private int planeFlightRevision;
    private bool planeFlying;
    private void StopTelegramPlaneFlight()
    {
        ++planeFlightRevision;planeFlying=false;
        Motion.ClearContentMotion(FlyingTelegramPlane);FlyingTelegramPlane.Visibility=Visibility.Collapsed;
        Motion.ClearContentMotion(CompactCardIcon);CompactCardIcon.Opacity=CompactCardBrand.Source==null?1:0;
        CompactCardBrand.BeginAnimation(OpacityProperty,null);CompactCardBrand.Opacity=1;
    }
    private void FlyTelegramPlane() => StopTelegramPlaneFlight();
}
