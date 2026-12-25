namespace Sahod.Domain.Rates;

/// <summary>
/// The rates published by SSS, PhilHealth, Pag-IBIG and BIR that were in force in 2025 and 2026, used to seed a
/// new database. They were taken from summaries of the agencies' schedules (see docs/requirements.md §6);
/// check them against the official issuances before running a real payroll.
/// </summary>
public static class PublishedRates
{
    /// <summary>RA 11199 schedule from January 2025: 15% of the MSC (5% employee, 10% employer), MSC ₱5,000–₱35,000.</summary>
    public static SssTable Sss2025 { get; } = new(
        effectiveFrom: new DateOnly(2025, 1, 1),
        employeeRate: 0.05m,
        employerRate: 0.10m,
        minimumCredit: 5_000m,
        maximumCredit: 35_000m,
        creditStep: 500m,
        ecBelowThreshold: 10m,
        ecFromThreshold: 30m,
        ecThresholdCredit: 15_000m);

    /// <summary>5% of basic salary between ₱10,000 and ₱100,000, shared equally (since January 2024).</summary>
    public static PhilHealthTable PhilHealth2024 { get; } = new(new DateOnly(2024, 1, 1), 0.05m, 10_000m, 100_000m);

    /// <summary>2% each on a fund salary of up to ₱10,000; 1% for employees earning ₱1,500 or less (since February 2024).</summary>
    public static PagIbigTable PagIbig2024 { get; } = new(new DateOnly(2024, 2, 1), 0.02m, 0.01m, 1_500m, 0.02m, 10_000m);

    /// <summary>Semi-monthly table of RR 11-2018 Annex E, for compensation from 1 January 2023.</summary>
    public static WithholdingTable SemiMonthly2023 { get; } = new(new DateOnly(2023, 1, 1),
    [
        new(0m, 0m, 0m),
        new(10_417m, 0m, 0.15m),
        new(16_667m, 937.50m, 0.20m),
        new(33_333m, 4_270.70m, 0.25m),
        new(83_333m, 16_770.70m, 0.30m),
        new(333_333m, 91_770.70m, 0.35m),
    ]);

    /// <summary>The graduated income tax table of the TRAIN law (RA 10963), for taxable income from 1 January 2023.</summary>
    public static WithholdingTable Annual2023 { get; } = new(new DateOnly(2023, 1, 1),
    [
        new(0m, 0m, 0m),
        new(250_000m, 0m, 0.15m),
        new(400_000m, 22_500m, 0.20m),
        new(800_000m, 102_500m, 0.25m),
        new(2_000_000m, 402_500m, 0.30m),
        new(8_000_000m, 2_202_500m, 0.35m),
    ]);

    public static StatutoryRates Current { get; } = new(Sss2025, PhilHealth2024, PagIbig2024, SemiMonthly2023, Annual2023);
}
