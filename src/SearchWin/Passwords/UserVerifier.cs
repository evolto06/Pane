using Windows.Security.Credentials.UI;

namespace SearchWin.Passwords;

/// <summary>Asks the person to prove it is them before a saved password is copied.</summary>
public interface IUserVerifier
{
    Task<bool> VerifyAsync(string reason);
}

/// <summary>Windows Hello (or the PIN or password it falls back to). With none set up, nothing is copied.</summary>
public sealed class WindowsHelloVerifier : IUserVerifier
{
    public async Task<bool> VerifyAsync(string reason)
    {
        try
        {
            if (await UserConsentVerifier.CheckAvailabilityAsync() != UserConsentVerifierAvailability.Available)
                return false;
            return await UserConsentVerifier.RequestVerificationAsync(reason) == UserConsentVerificationResult.Verified;
        }
        catch
        {
            return false;
        }
    }
}
