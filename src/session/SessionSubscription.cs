using System;

namespace MoonlightTogether
{
    /// <summary>
    /// The session-rebind idiom, named once: components that listen to GhostSession events
    /// must re-subscribe whenever GhostSession.Active changes (sessions are created and
    /// disposed per connection). Three components hand-rolled the same ~10-line block before
    /// this existed; each now owns one of these and calls Update() per frame.
    /// </summary>
    internal sealed class SessionSubscription
    {
        private readonly Action<GhostSession> subscribe;
        private readonly Action<GhostSession> unsubscribe;
        private GhostSession current;

        public SessionSubscription(Action<GhostSession> subscribe, Action<GhostSession> unsubscribe)
        {
            this.subscribe = subscribe;
            this.unsubscribe = unsubscribe;
        }

        public void Update()
        {
            if (GhostSession.Active == current) return;
            if (current != null) unsubscribe(current);
            current = GhostSession.Active;
            if (current != null) subscribe(current);
        }
    }
}
