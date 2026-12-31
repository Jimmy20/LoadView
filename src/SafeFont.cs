namespace LoadView
{
    // The size a Font made from a setting is given. Settings checks every size as it reads one (see
    // Settings.ClampAll), but the Font constructor throws on a size that is not a positive, finite number,
    // and it throws while the overlay lays itself out or paints: at its start, before anything else runs,
    // so on every start. A size that slips past those checks some other way is made a sane one here
    // instead of taking the overlay down with it. Sizes in range pass through unchanged.
    internal static class SafeFont
    {
        public const float Fallback = 9f;      // the overlay's own text size
        public const float Min = 1f, Max = 1000f;

        public static float Size(float size)
        {
            if (float.IsNaN(size) || float.IsInfinity(size) || size <= 0) return Fallback;
            if (size < Min) return Min;
            if (size > Max) return Max;
            return size;
        }
    }
}
