namespace Sahod.Domain.Users;

public enum UserRole
{
    /// <summary>Manages user accounts and the statutory rate tables; sees no pay data.</summary>
    Admin,

    /// <summary>Maintains employees, salaries, holidays and timesheets; prepares pay runs.</summary>
    PayrollOfficer,

    /// <summary>Reviews and approves pay runs prepared by someone else.</summary>
    Approver,

    /// <summary>Reads their own payslips.</summary>
    Employee,
}

/// <summary>A person who can sign in. The lockout rules live here so they are unit-tested.</summary>
public sealed class User
{
    public const int EmailMaxLength = 254;
    public const int FullNameMaxLength = 100;

    private User()
    {
    }

    public User(string email, string fullName, UserRole role, DateTime createdUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);

        Id = Guid.CreateVersion7(createdUtc);
        Email = NormalizeEmail(email);
        FullName = fullName.Trim();
        Role = role;
        CreatedUtc = createdUtc;
    }

    public Guid Id { get; private set; }

    /// <summary>Stored trimmed and lower-case, so sign-in is case-insensitive.</summary>
    public string Email { get; private set; } = string.Empty;

    public string FullName { get; private set; } = string.Empty;

    public string PasswordHash { get; private set; } = string.Empty;

    public UserRole Role { get; private set; }

    public int FailedLoginCount { get; private set; }

    public DateTime? LockoutEndUtc { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public void SetPasswordHash(string passwordHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);
        PasswordHash = passwordHash;
    }

    public bool IsLockedOut(DateTime nowUtc) => LockoutEndUtc is { } end && end > nowUtc;

    /// <summary>After <paramref name="maxAttempts"/> failures in a row the account is locked and the count restarts.</summary>
    public void RegisterFailedLogin(DateTime nowUtc, int maxAttempts, TimeSpan lockoutDuration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        if (++FailedLoginCount >= maxAttempts)
        {
            LockoutEndUtc = nowUtc + lockoutDuration;
            FailedLoginCount = 0;
        }
    }

    public void RegisterSuccessfulLogin()
    {
        FailedLoginCount = 0;
        LockoutEndUtc = null;
    }
}
