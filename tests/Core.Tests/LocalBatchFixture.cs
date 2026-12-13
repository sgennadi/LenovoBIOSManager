using LenovoBiosManager.Core;

internal sealed class LocalBatchFixture(Inventory inventory,RemoteReviewedChoice[] rows):IBiosProvider
{
    public Inventory Scan()=>inventory with{CapturedAt=DateTimeOffset.UtcNow};
    public string[] Selections(string name)=>rows.Single(r=>r.Name==name).Choices;
    public string Stage(string name,string value)=>throw new InvalidOperationException("Use bound fixture session.");
    public string Save()=>throw new InvalidOperationException("Use bound fixture session.");
}
