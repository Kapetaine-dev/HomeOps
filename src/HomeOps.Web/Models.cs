namespace HomeOps.Web;

public sealed class SetupForm
{
    public string? Secret { get; set; }
    public string? Login { get; set; }
    public string? Password { get; set; }
    public string? Confirmation { get; set; }
}

public sealed class LoginForm
{
    public string? Login { get; set; }
    public string? Password { get; set; }
    public string? ReturnUrl { get; set; }
}

public sealed class PasswordForm
{
    public string? CurrentPassword { get; set; }
    public string? NewPassword { get; set; }
    public string? Confirmation { get; set; }
}

public sealed class KioskForm
{
    public string? KioskSecret { get; set; }
}

public sealed record ProfilePage(string Login, string? LastSuccessfulLogin, string SessionStarted, PasswordForm Form);
