namespace ColoringApp.Api.Authentication;

internal sealed class Account
{
    public Guid Id { get; init; }
    public required string Email { get; init; }
    public required string NormalizedEmail { get; init; }
    public DateTime CreatedAt { get; init; }
}

internal sealed class AccountSession
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime ExpiresAt { get; init; }
}

internal enum ChallengeState { Pending, Delivered, Failed, Consumed }

internal sealed class LoginChallenge
{
    public Guid Id { get; init; }
    public required string Email { get; init; }
    public required string NormalizedEmail { get; init; }
    public required byte[] Verifier { get; init; }
    public DateTime ExpiresAt { get; init; }
    public DateTime ResendAt { get; init; }
    public int Attempts { get; set; }
    public ChallengeState State { get; set; }
}
