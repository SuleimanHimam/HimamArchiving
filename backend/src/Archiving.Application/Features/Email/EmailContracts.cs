using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Email;

public sealed record EmailTopicDto(string Key, bool Enabled);

/// <summary>Never carries the mail server's password or user name.</summary>
public sealed record EmailStatusDto(string Mode, bool Ready, string? Host, int Port, string? From, bool HasLinks,
    IReadOnlyList<EmailTopicDto> Topics);

public sealed record SaveEmailTopicsRequest(IReadOnlyList<string> Enabled);

public sealed record EmailLogQuery(string? State = null, string? Search = null, int Page = 1, int PageSize = 25);

/// <summary>The subject only: the body stays with the notification, which is its recipient's own.</summary>
public sealed record EmailLogItem(long Id, DateTime CreatedAt, string? RecipientName, string? Address, string Subject,
    string State, string? Error, DateTime? SentAt, int Attempts);

public sealed record UserEmailDto(long UserId, string FullName, string LoginEmail, string? NotificationEmail, bool Muted);

public sealed record SaveUserEmailRequest(string? Email, bool Muted);

public sealed record MyEmailsDto(string Mode, string? Address, bool Muted, IReadOnlyList<EmailLogItem> Recent);

public interface IEmailAdminService
{
    Task<EmailStatusDto> StatusAsync(CancellationToken ct = default);
    Task<Result<EmailStatusDto>> SaveTopicsAsync(SaveEmailTopicsRequest request, CancellationToken ct = default);
    /// <summary>Sends one message to the caller's own address; never to an address from the request.</summary>
    Task<Result<string>> SendTestAsync(CancellationToken ct = default);
    Task<PagedResult<EmailLogItem>> LogAsync(EmailLogQuery query, CancellationToken ct = default);
    Task<Result<bool>> RetryAsync(long id, CancellationToken ct = default);
    Task<PagedResult<UserEmailDto>> UsersAsync(string? search, int page, int pageSize, CancellationToken ct = default);
    Task<Result<UserEmailDto>> SaveUserAsync(long userId, SaveUserEmailRequest request, CancellationToken ct = default);
    /// <summary>The caller's own address and the e-mails sent to them.</summary>
    Task<MyEmailsDto> MineAsync(CancellationToken ct = default);
}
