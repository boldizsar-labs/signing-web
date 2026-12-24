namespace DirectSigner.Web.Services;

/// <summary>An error whose message is meant for the user, already in the UI language.</summary>
public sealed class UserErrorException(string message) : Exception(message);
