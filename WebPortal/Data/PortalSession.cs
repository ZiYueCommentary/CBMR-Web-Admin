namespace CbmrWebAdmin.WebPortal.Data;

internal sealed class PortalSession
{
    public string Id { get; set; } = null!;
    public string UserId { get; set; } = null!;
    public ApplicationUser User { get; set; } = null!;
    public DateTime ExpiresUtc { get; set; }
}
