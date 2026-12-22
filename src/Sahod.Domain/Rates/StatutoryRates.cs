namespace Sahod.Domain.Rates;

/// <summary>The four rate tables a payslip is computed with.</summary>
public sealed record StatutoryRates(SssTable Sss, PhilHealthTable PhilHealth, PagIbigTable PagIbig, WithholdingTable Withholding);
