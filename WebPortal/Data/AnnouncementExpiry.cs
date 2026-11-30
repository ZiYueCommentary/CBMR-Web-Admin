namespace CbmrWebAdmin.WebPortal.Data;

internal static class AnnouncementExpiry
{
    internal static readonly DateTime NeverUtc = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
}
