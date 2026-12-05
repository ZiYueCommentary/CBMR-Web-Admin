using MessagePack;

namespace CbmrWebAdmin.Shared.Requests;

[MessagePackObject]
public sealed class OwnMuteListRequest
{
    [Key(0)] public required string IssuerId { get; init; }
    [Key(1)] public BanStatus Status { get; init; }
}
