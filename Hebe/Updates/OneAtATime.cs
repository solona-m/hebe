namespace Hebe.Updates;

/// <summary>Background work that never runs twice at once. Asked for while it runs, it runs once more afterwards.</summary>
public sealed class OneAtATime
{
    public bool Wanted { get; private set; }
    public bool Running { get; private set; }

    public void Ask() => Wanted = true;

    public bool TryStart()
    {
        if (!Wanted || Running) return false;
        (Wanted, Running) = (false, true);
        return true;
    }

    public void Ended() => Running = false;
}
