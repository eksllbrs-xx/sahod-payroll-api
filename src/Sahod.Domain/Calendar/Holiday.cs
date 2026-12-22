namespace Sahod.Domain.Calendar;

/// <summary>A date in the company's holiday calendar, as proclaimed for the year.</summary>
public sealed class Holiday
{
    public const int NameMaxLength = 100;

    private Holiday()
    {
    }

    public Holiday(DateOnly date, HolidayKind kind, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Date = date;
        Kind = kind;
        Name = name.Trim();
    }

    public DateOnly Date { get; private set; }

    public HolidayKind Kind { get; private set; }

    public string Name { get; private set; } = string.Empty;
}
