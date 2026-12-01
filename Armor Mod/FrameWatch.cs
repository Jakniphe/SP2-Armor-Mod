using UnityEngine;

namespace ArmorFragments
{
    // Logs a frame that took much longer than the frames around it (a hitch), with how long before it the last shot was fired and the last
    // shell hit, so a stutter can be put down to the shot, the hit or neither. The usual frame time is a running average, so a slow
    // computer's ordinary frames are not hitches; a hitch is a frame at least HitchRatio times that and HitchExtra longer.
    internal static class FrameWatch
    {
        private const float HitchRatio = 1.8f;
        private const float HitchExtra = 0.03f;   // seconds

        private static float lastShot = -1f, lastHit = -1f, usual = -1f;

        public static void Shot() { lastShot = Time.realtimeSinceStartup; }
        public static void Hit() { lastHit = Time.realtimeSinceStartup; }

        public static void Tick()
        {
            float dt = Time.unscaledDeltaTime;
            if (Time.frameCount < 10 || dt <= 0f) return;
            if (usual < 0f) { usual = dt; return; }
            bool hitch = dt > usual * HitchRatio && dt > usual + HitchExtra;
            if (!hitch) usual = Mathf.Lerp(usual, dt, 0.05f);   // a hitch doesn't count toward the usual
            if (!hitch || dt > 1f) return;                       // a load of a second or more is no stutter
            float now = Time.realtimeSinceStartup;
            ArmorFragmentsPlugin.Log.LogInfo("[HITCH] a frame took " + (dt * 1000f).ToString("F0") + " ms (usual " + (usual * 1000f).ToString("F0") + " ms)" +
                                             Since(" after the last shot", lastShot, now) + Since(", after the last hit", lastHit, now));
        }

        private static string Since(string what, float at, float now)
        {
            if (at < 0f || now - at > 2f) return "";
            return what + " " + ((now - at) * 1000f).ToString("F0") + " ms before";
        }
    }
}
