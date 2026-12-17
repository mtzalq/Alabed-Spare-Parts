namespace Alabed.Domain.Entities.Settings;

/// <summary>
/// General key/value setting (SYS-06). Known keys: TrackInventory (PO-07, default off),
/// AllowNegativeStock (P-02, default off), CostingMethod (PO-03, default WeightedAverage),
/// CurrencyName (PO-22, for amount-in-words), NearExpiryDays (BAT-03, default 90).
/// </summary>
public class AppSetting
{
    public const string TrackInventoryKey = "TrackInventory";
    public const string AllowNegativeStockKey = "AllowNegativeStock";
    public const string CostingMethodKey = "CostingMethod";
    public const string CurrencyNameKey = "CurrencyName";
    public const string NearExpiryDaysKey = "NearExpiryDays";
    public const string BusinessTimeZoneKey = "BusinessTimeZone";

    public string Key { get; private set; }
    public string Value { get; private set; }

    private AppSetting()
    {
        Key = string.Empty;
        Value = string.Empty;
    }

    public AppSetting(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Setting key is required.");

        Key = key.Trim();
        Value = value ?? string.Empty;
    }

    public void SetValue(string value) => Value = value ?? string.Empty;
}
