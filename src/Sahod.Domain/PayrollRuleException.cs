namespace Sahod.Domain;

/// <summary>A pay rule or a rate table was broken. The API turns it into a 400 response.</summary>
public sealed class PayrollRuleException(string message) : Exception(message);
