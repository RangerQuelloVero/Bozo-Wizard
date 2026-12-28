namespace WheelWizard.ModPacks.Online;

/// <summary>The server of HNS Plus, made from WiiLink WFC's and answering the same way.</summary>
public interface IBozoWfcApi : IWiiLinkApi
{
    // Its certificate is refused by Windows. Nothing is sent to it, and it only lists who is playing.
    const string Address = "http://api.5c04a5cb.nip.io";
}
