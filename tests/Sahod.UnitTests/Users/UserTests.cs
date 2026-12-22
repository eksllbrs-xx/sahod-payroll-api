using Sahod.Domain.Users;

namespace Sahod.UnitTests.Users;

public class UserTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Email_is_stored_trimmed_and_lower_case() =>
        Assert.Equal("ana@example.com", new User("  Ana@Example.COM ", "Ana", UserRole.PayrollOfficer, Now).Email);

    [Fact]
    public void Locks_after_the_maximum_failures_in_a_row_then_unlocks_after_the_lockout()
    {
        var user = new User("ana@example.com", "Ana", UserRole.PayrollOfficer, Now);

        for (var i = 0; i < 4; i++)
        {
            user.RegisterFailedLogin(Now, maxAttempts: 5, TimeSpan.FromMinutes(15));
        }

        Assert.False(user.IsLockedOut(Now));
        user.RegisterFailedLogin(Now, maxAttempts: 5, TimeSpan.FromMinutes(15));
        Assert.True(user.IsLockedOut(Now.AddMinutes(14)));
        Assert.False(user.IsLockedOut(Now.AddMinutes(15)));
    }

    [Fact]
    public void A_successful_sign_in_resets_the_failure_count()
    {
        var user = new User("ana@example.com", "Ana", UserRole.PayrollOfficer, Now);
        for (var i = 0; i < 4; i++)
        {
            user.RegisterFailedLogin(Now, 5, TimeSpan.FromMinutes(15));
        }

        user.RegisterSuccessfulLogin();
        user.RegisterFailedLogin(Now, 5, TimeSpan.FromMinutes(15));

        Assert.False(user.IsLockedOut(Now));
        Assert.Equal(1, user.FailedLoginCount);
    }
}
