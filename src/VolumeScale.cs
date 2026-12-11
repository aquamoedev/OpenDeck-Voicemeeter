using System;

namespace OpenDeckVoicemeeter {
    internal static class VolumeScale {
        public const float MinDb = -60f;
        public const float MaxDb = 12f;
        private const float Range = MaxDb - MinDb;

        public static float ToDb(float percent) {
            return (float)(MinDb + Range * (ClampPercent(percent) / 100.0));
        }
        public static float StepDb(float db, float points) {
            return ClampDb((float)(db + Range * (points / 100.0)));
        }
        public static float ClampPercent(float percent) {
            return Math.Max(0f, Math.Min(100f, percent));
        }
        public static float ToPercent(float db) {
            return (float)((ClampDb(db) - (double)MinDb) * 100.0 / Range);
        }
        public static float ClampDb(float db) {
            return Math.Max(MinDb, Math.Min(MaxDb, db));
        }
    }
}
