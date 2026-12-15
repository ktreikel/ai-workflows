namespace EmailTriage;

/// <summary>Sissetulev e-kiri sellisel kujul, nagu töövoog seda näeb.</summary>
public sealed record Email(string From, string Subject, string Body, DateTimeOffset? ReceivedAt = null);
