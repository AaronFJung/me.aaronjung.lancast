using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AaronJung.LanCast
{
    public enum PairingOutcome
    {
        Pending,
        Approved,
        Denied,
        TimedOut,

        // The browser gave up or LanCast was disabled while we were asking.
        Cancelled
    }

    // "A person is trying to connect, does this code match?" Show Code and call Approve() or Deny().
    public class PairingRequest
    {
        private readonly TaskCompletionSource<PairingOutcome> decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly DateTime startedAt = DateTime.UtcNow;

        public ViewerInfo Viewer { get; }

        // 6 digits, the page shows the same ones.
        public string Code { get; }

        public PairingOutcome Outcome { get; private set; } = PairingOutcome.Pending;

        // How long the headset waits, and how much of it is left. For a countdown on your popup, it declines itself at zero.
        public float TimeoutSeconds { get; }

        public float SecondsLeft => (float)Math.Max(0.0, this.TimeoutSeconds - (DateTime.UtcNow - this.startedAt).TotalSeconds);

        // Raised once, whatever the outcome. Close your popup here, it also fires on a timeout.
        public event Action Closed;

        internal Task<PairingOutcome> Decision => this.decision.Task;

        internal PairingRequest(ViewerInfo viewer, string code, float timeoutSeconds)
        {
            this.Viewer = viewer;
            this.Code = code;
            this.TimeoutSeconds = timeoutSeconds;
        }

        public void Approve() => this.Close(PairingOutcome.Approved);

        public void Deny() => this.Close(PairingOutcome.Denied);

        internal void Expire() => this.Close(PairingOutcome.TimedOut);

        internal void Cancel() => this.Close(PairingOutcome.Cancelled);

        private void Close(PairingOutcome outcome)
        {
            // First answer wins.
            if (this.Outcome != PairingOutcome.Pending)
            {
                return;
            }

            this.Outcome = outcome;
            this.decision.TrySetResult(outcome);
            this.Closed?.Invoke();
        }
    }

    internal enum PairingFailure
    {
        Denied,
        TimedOut,
        Busy
    }

    internal sealed class PairingException : Exception
    {
        public PairingFailure Failure { get; }

        public PairingException(PairingFailure failure, string message) : base(message)
        {
            this.Failure = failure;
        }
    }

    // Decides who gets to watch. Unity's thread only.
    internal class PairingGate
    {
        // Returns false if nobody is listening for requests.
        private readonly Func<PairingRequest, bool> raise;

        private const string PrefsKey = "LanCast.ApprovedTokens";
        private const int MaxRemembered = 10;

        // The last browsers we approved, oldest first. They send their token back so a reconnect doesn't ask again,
        // and they're kept across app restarts. Loaded on first use, which is always on Unity's thread.
        private List<string> tokens;

        private List<string> Tokens => this.tokens ??= new List<string>(PlayerPrefs.GetString(PrefsKey, "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));

        // One question at a time, otherwise the page's retry would stack up popups.
        private PairingRequest pending;

        public PairingGate(Func<PairingRequest, bool> raise)
        {
            this.raise = raise;
        }

        // Returns the token the browser should remember. Throws PairingException if it's a no.
        public async Task<string> AuthorizeAsync(ViewerInfo viewer, string code, string token, int timeoutMilliseconds, CancellationToken cancellation)
        {
            if (token != null && this.Tokens.Contains(token))
            {
                viewer.IsPaired = true;
                return token;
            }

            if (code == null || code.Length != 6 || !code.All(char.IsDigit))
            {
                throw new ArgumentException("The page sent no 6 digit pairing code");
            }

            if (this.pending != null)
            {
                throw new PairingException(PairingFailure.Busy, "Another viewer is waiting for approval");
            }

            var request = new PairingRequest(viewer, code, timeoutMilliseconds / 1000f);
            this.pending = request;

            try
            {
                if (!this.raise(request))
                {
                    request.Cancel();
                    Debug.LogWarning($"LanCast: {viewer.RemoteAddress} wants to connect (code {request.Code}) but nothing is listening for LanCast.PairingRequested.");
                    throw new PairingException(PairingFailure.Denied, "No pairing UI is listening. Subscribe to LanCast.PairingRequested or set Pairing Mode to Off");
                }

                using var timeout = new CancellationTokenSource();
                using var registration = cancellation.Register(request.Cancel);

                var finished = await Task.WhenAny(request.Decision, Task.Delay(timeoutMilliseconds, timeout.Token));
                if (finished != request.Decision)
                {
                    request.Expire();
                }
                timeout.Cancel();

                switch (await request.Decision)
                {
                    case PairingOutcome.Approved:
                        var newToken = NewToken();
                        this.Remember(newToken);
                        viewer.IsPaired = true;
                        return newToken;

                    case PairingOutcome.Denied:
                        throw new PairingException(PairingFailure.Denied, "The headset user denied the request");

                    case PairingOutcome.TimedOut:
                        throw new PairingException(PairingFailure.TimedOut, "Nobody approved the request in time");

                    default:
                        throw new OperationCanceledException();
                }
            }
            finally
            {
                this.pending = null;
            }
        }

        // For when LanCast is disabled mid question.
        public void CancelPending()
        {
            this.pending?.Cancel();
        }

        public void RevokeAll()
        {
            this.tokens = new List<string>();
            PlayerPrefs.DeleteKey(PrefsKey);
            PlayerPrefs.Save();
        }

        private void Remember(string token)
        {
            var list = this.Tokens;
            list.Add(token);

            while (list.Count > MaxRemembered)
            {
                list.RemoveAt(0);
            }

            PlayerPrefs.SetString(PrefsKey, string.Join(",", list));
            PlayerPrefs.Save();
        }

        private static string NewToken()
        {
            var bytes = new byte[16];

            using var random = RandomNumberGenerator.Create();
            random.GetBytes(bytes);

            return BitConverter.ToString(bytes).Replace("-", "");
        }
    }
}
