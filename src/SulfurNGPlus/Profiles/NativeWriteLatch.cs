using System;

namespace SulfurNGPlus.Profiles;

// Pure completion gate for a native save transaction. The caller forwards
// every native callback result unchanged; only one verified completion may
// publish the paired sidecar. Error results are latched even if OK follows.
internal sealed class NativeWriteLatch
{
    public Guid Token { get; } = Guid.NewGuid();
    public bool Failed { get; private set; }
    public bool Completed => Published == 1;
    public bool AnyCallback { get; private set; }
    public bool LateCallback { get; private set; }
    public int Published { get; private set; }

    public void Observe(bool succeeded)
    {
        AnyCallback = true;
        if (Completed) { LateCallback = true; return; }
        if (!succeeded) Failed = true;
    }

    public void Abort() => Failed = true;

    public bool TryPublish(Func<bool> verified, Action publish)
    {
        if (Completed || Failed || !AnyCallback || verified == null || publish == null) return false;
        bool ok;
        try { ok = verified(); }
        catch { Failed = true; return false; }
        if (!ok) return false;
        try { publish(); }
        catch { Failed = true; return false; }
        Published = 1;
        return true;
    }
}
