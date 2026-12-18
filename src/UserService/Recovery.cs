using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

internal sealed class Recovery(UserDb db, IConnectionMultiplexer redis, IConfiguration config,
    IPasswordHasher<User> hasher, ILogger<Recovery> logger)
{
    private const string IssueScript = """
        if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
        redis.call('SET', KEYS[2], '1', 'EX', 60)
        redis.call('HSET', KEYS[1], 'hash', ARGV[1], 'version', ARGV[2], 'attempts', '0')
        redis.call('EXPIRE', KEYS[1], 900)
        return 1
        """;

    private const string CheckScript = """
        local expected = redis.call('HGET', KEYS[1], 'hash')
        if not expected then return false end
        if expected == ARGV[1] then
            local version = redis.call('HGET', KEYS[1], 'version')
            redis.call('DEL', KEYS[1])
            return version
        end
        if redis.call('HINCRBY', KEYS[1], 'attempts', 1) >= 5 then redis.call('DEL', KEYS[1]) end
        return false
        """;

    public async Task Send(string normalizedEmail, CancellationToken ct)
    {
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail && u.DeletedAt == null, ct);
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var key = Key(normalizedEmail);
        var issued = await redis.GetDatabase().ScriptEvaluateAsync(IssueScript, [key, key + ":cooldown"],
            [Mac(normalizedEmail + ":" + code), account?.Version ?? ""]).WaitAsync(ct);
        if ((int)issued != 1 || account is null) return;

        var yandexAddress = config["EmailSettings:Address"]?.Trim();
        var yandexPassword = config["EmailSettings:Password"];
        var useYandex = !string.IsNullOrWhiteSpace(yandexAddress) || !string.IsNullOrWhiteSpace(yandexPassword);
        if (useYandex && (string.IsNullOrWhiteSpace(yandexAddress) || string.IsNullOrWhiteSpace(yandexPassword)))
        {
            logger.LogWarning("Yandex SMTP requires both an address and an app password.");
            return;
        }

        var from = useYandex ? yandexAddress! : ApiSetup.Required(config, "Smtp:From");
        var host = useYandex ? "smtp.yandex.ru" : ApiSetup.Required(config, "Smtp:Host");
        var port = useYandex ? 587 : config.GetValue("Smtp:Port", 1025);
        var username = useYandex ? yandexAddress : config["Smtp:Username"];
        var password = useYandex ? yandexPassword : config["Smtp:Password"];

        using var message = new MailMessage
        {
            From = new MailAddress(from, "Ключник", Encoding.UTF8),
            Subject = "Ключник · Восстановление пароля",
            SubjectEncoding = Encoding.UTF8
        };
        message.To.Add(account.Email);
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
            $"Ключник\n\nКод восстановления пароля: {code}\n\nКод действует 15 минут. Если вы не запрашивали восстановление, просто проигнорируйте это письмо.",
            Encoding.UTF8, "text/plain"));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
            $"""
            <!doctype html>
            <html lang="ru">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Восстановление пароля</title>
            </head>
            <body style="margin:0;background:#f5eee7;color:#351505;font-family:Arial,sans-serif;">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background:#f5eee7;">
                <tr><td align="center" style="padding:24px 12px;">
                  <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:520px;background:#ffffff;border-radius:20px;overflow:hidden;">
                    <tr><td style="background:#351505;padding:20px 24px;color:#ffffff;font: bold 22px Georgia,serif;">Ключник</td></tr>
                    <tr><td style="padding:24px;border-left:5px solid #9a7152;">
                      <h1 style="margin:0 0 14px;font:normal 28px Georgia,serif;">Восстановление пароля</h1>
                      <p style="margin:0 0 18px;font-size:16px;line-height:1.55;">Введите этот код на странице восстановления пароля в «Ключнике».</p>
                      <p style="margin:0 0 16px;padding:14px;background:#0c2862;border-radius:12px;color:#ffffff;text-align:center;font:bold 29px monospace;letter-spacing:5px;">{code}</p>
                      <p style="margin:0 0 12px;font-size:15px;line-height:1.5;">Код действует 15 минут.</p>
                      <p style="margin:0;color:#6b5548;font-size:14px;line-height:1.5;">Если вы не запрашивали восстановление, просто проигнорируйте это письмо.</p>
                    </td></tr>
                  </table>
                </td></tr>
              </table>
            </body>
            </html>
            """, Encoding.UTF8, "text/html"));
        using var smtp = new SmtpClient(host, port)
        {
            EnableSsl = useYandex || config.GetValue<bool>("Smtp:UseTls")
        };
        if (!string.IsNullOrWhiteSpace(username) || !string.IsNullOrWhiteSpace(password))
        {
            if (!smtp.EnableSsl || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                logger.LogWarning("SMTP authentication requires TLS, a username, and a password.");
                return;
            }

            smtp.Credentials = new NetworkCredential(username, password);
        }

        try { await smtp.SendMailAsync(message, ct); }
        catch (SmtpException) { logger.LogWarning("SMTP recovery message delivery failed."); }
    }

    public async Task<bool> Reset(string normalizedEmail, string code, string password, CancellationToken ct)
    {
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail && u.DeletedAt == null, ct);
        if (account is null) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await UserEndpoints.LockUser(db, account.Id, ct);
        if (user is null || user.NormalizedEmail != normalizedEmail) return false;
        var version = (string?)await redis.GetDatabase().ScriptEvaluateAsync(CheckScript, [Key(normalizedEmail)],
            [Mac(normalizedEmail + ":" + code)]).WaitAsync(ct);
        if (version is null || version != user.Version) return false;

        user.HashPassword = hasher.HashPassword(user, password);
        user.Version = Guid.NewGuid().ToString("N");
        await UserEndpoints.Revoke(db, user.Id, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private string Key(string email) => "recovery:" + Mac(email);
    private string Mac(string input) => Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(ApiSetup.Required(config, "Recovery:Key")), Encoding.UTF8.GetBytes(input)));
}
