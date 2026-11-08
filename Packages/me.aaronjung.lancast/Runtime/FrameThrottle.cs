namespace AaronJung.LanCast
{
    public class FrameThrottle
    {
        // When ShouldRender() should say yes next.
        private float nextRenderTime;

        // Only render at the FPS. The encoder would throw the extra frames away anyway.
        public bool ShouldRender(float time, float deltaTime, float interval)
        {
            // Half a frame of slack. Frame times jitter, so "exactly 3 frames" can land a hair under 1/FPS and slip to 4.
            if (time < this.nextRenderTime - deltaTime * 0.5f)
            {
                return false;
            }

            this.nextRenderTime = time + interval;
            return true;
        }
    }
}
