namespace WheelWizard.ModPacks.Views;

/// <summary>
/// What is being got from GameBanana. It is kept apart from the page, so it goes on when the page is left and the next
/// one shows how far it is.
/// </summary>
public sealed class GameBananaDownload
{
    /// <summary>One at a time: two of them would write to the same folder. Null when nothing is being got.</summary>
    public MyStuffResult? Running { get; private set; }

    public event Action? Finished;

    public bool Start(MyStuffResult result)
    {
        if (Running != null)
            return false;
        Running = result;
        return true;
    }

    public void Finish()
    {
        Running = null;
        Finished?.Invoke();
    }
}
