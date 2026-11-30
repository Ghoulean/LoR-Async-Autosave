namespace AsyncAutosave.Model
{
    internal sealed record OverlayState(OverlayPhase Phase, float HideAt)
    {
        public static readonly OverlayState Hidden = new OverlayState(OverlayPhase.Hidden, 0f);
    }
}
