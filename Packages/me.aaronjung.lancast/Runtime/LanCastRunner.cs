using System;
using System.Collections;
using UnityEngine;

namespace AaronJung.LanCast
{
    // Later than other scripts, so the stream camera has moved by the time it is rendered.
    [DefaultExecutionOrder(100)]
    internal class LanCastRunner : MonoBehaviour
    {
        private LanCastService service;

        public static LanCastRunner Create(LanCastService service)
        {
            var gameObject = new GameObject("LanCast") 
            { 
                hideFlags = HideFlags.HideInHierarchy 
            };
            DontDestroyOnLoad(gameObject);

            var runner = gameObject.AddComponent<LanCastRunner>();
            runner.service = service;
            return runner;
        }

        // LateUpdate is called once per frame after every Update, so the camera sees where everything ended up this frame.
        private void LateUpdate()
        {
            this.service.Tick();
        }

        // Unity calls this on the main thread right before it stops the loop (true), so a "paused" message can still go out from here.
        private void OnApplicationPause(bool paused)
        {
            this.service.SetPaused(paused);
        }

        private void OnApplicationQuit()
        {
            LanCast.Shutdown();
        }

        public void RunAfter(float seconds, Action action)
        {
            this.StartCoroutine(this.RunAfterRoutine(seconds, action));
        }

        private IEnumerator RunAfterRoutine(float seconds, Action action)
        {
            yield return new WaitForSecondsRealtime(seconds);
            action();
        }

        public void DestroySelf()
        {
            Destroy(this.gameObject);
        }
    }
}
