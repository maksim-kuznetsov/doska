using Doska.Application.Abstractions;
using Doska.Application.Ads;
using Doska.Application.Common;
using Doska.Domain.Entities;
using Doska.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Doska.Application.Moderation;

/// <summary>Элемент очереди проверки с данными объявления и контекстом автора.</summary>
public sealed record ModerationQueueItem(
    Guid Id,
    string Title,
    string Description,
    decimal Price,
    string CityName,
    string CategoryName,
    string Contacts,
    string AuthorEmail,
    bool AuthorIsTrusted,
    int AuthorApprovedAdsCount,
    DateTimeOffset SubmittedAt,
    IReadOnlyList<AdPhotoSummary> Photos);

/// <summary>Результат решения модератора по объявлению.</summary>
public sealed record ModerationDecision(Guid AdId, string Status, bool TrustGranted);

/// <summary>Элемент списка просроченных (архивных) объявлений с данными объявления и автора.</summary>
public sealed record ExpiredAdItem(
    Guid Id,
    string Title,
    string Description,
    decimal Price,
    string CityName,
    string CategoryName,
    string Contacts,
    string AuthorEmail,
    DateTimeOffset PublishedAt,
    IReadOnlyList<AdPhotoSummary> Photos);

/// <summary>Результат возврата просроченного объявления в публикацию.</summary>
public sealed record AdReturn(Guid AdId, string Status, DateTimeOffset PublishedAt);

/// <summary>Очередь проверки и решения модератора по объявлениям.</summary>
public sealed class ModerationService(IAppDbContext db, IEmailSender email, TimeProvider clock)
{
    /// <summary>Очередь объявлений на проверке: от самых старых к новым.</summary>
    public async Task<IReadOnlyList<ModerationQueueItem>> GetQueueAsync(
        CancellationToken cancellationToken = default)
        => await db.Ads
            .Where(ad => ad.Status == AdStatus.OnModeration)
            .OrderBy(ad => ad.CreatedAt)
            .Select(ad => new ModerationQueueItem(
                ad.Id,
                ad.Title,
                ad.Description,
                ad.Price,
                ad.City!.Name,
                ad.Category!.Name,
                ad.Contacts,
                ad.Author!.Email,
                ad.Author!.IsTrusted,
                ad.Author!.ApprovedAdsCount,
                ad.CreatedAt,
                ad.Photos
                    .OrderBy(photo => photo.SortOrder)
                    .Select(photo => new AdPhotoSummary(
                        photo.Id,
                        photo.FileName,
                        photo.ThumbnailFileName,
                        photo.ContentType,
                        photo.ByteSize,
                        photo.Width,
                        photo.Height,
                        photo.SortOrder))
                    .ToList()))
            .ToListAsync(cancellationToken);

    /// <summary>Список просроченных (архивных) объявлений: от недавно опубликованных к старым.</summary>
    public async Task<IReadOnlyList<ExpiredAdItem>> GetExpiredAsync(
        CancellationToken cancellationToken = default)
        => await db.Ads
            .Where(ad => ad.Status == AdStatus.Archived)
            .OrderByDescending(ad => ad.PublishedAt)
            .Select(ad => new ExpiredAdItem(
                ad.Id,
                ad.Title,
                ad.Description,
                ad.Price,
                ad.City!.Name,
                ad.Category!.Name,
                ad.Contacts,
                ad.Author!.Email,
                ad.PublishedAt,
                ad.Photos
                    .OrderBy(photo => photo.SortOrder)
                    .Select(photo => new AdPhotoSummary(
                        photo.Id,
                        photo.FileName,
                        photo.ThumbnailFileName,
                        photo.ContentType,
                        photo.ByteSize,
                        photo.Width,
                        photo.Height,
                        photo.SortOrder))
                    .ToList()))
            .ToListAsync(cancellationToken);

    /// <summary>Возвращает просроченное (архивное) объявление в публикацию на новый срок.</summary>
    public async Task<AdReturn> ReturnAsync(
        Guid adId,
        CancellationToken cancellationToken = default)
    {
        var ad = await LoadAdAsync(adId, cancellationToken);

        if (ad.Status != AdStatus.Archived)
        {
            throw new ServiceException(
                ServiceErrorKind.Conflict,
                "Вернуть в публикацию можно только просроченное (архивное) объявление.");
        }

        var now = clock.GetUtcNow();
        ad.Renew(now);

        await db.SaveChangesAsync(cancellationToken);

        return new AdReturn(ad.Id, ad.Status.ToString(), ad.PublishedAt);
    }

    /// <summary>Одобряет объявление и учитывает одобрение для доверия автора.</summary>
    public async Task<ModerationDecision> ApproveAsync(
        Guid adId,
        CancellationToken cancellationToken = default)
    {
        var ad = await LoadAdAsync(adId, cancellationToken);

        var now = clock.GetUtcNow();
        var firstApproval = ad.Approve(now);
        var trustGranted = false;
        if (firstApproval)
        {
            var author = await db.Users.FirstAsync(user => user.Id == ad.AuthorId, cancellationToken);
            trustGranted = !author.IsTrusted && author.RegisterApprovedAd(now);
        }

        await db.SaveChangesAsync(cancellationToken);

        return new ModerationDecision(ad.Id, ad.Status.ToString(), trustGranted);
    }

    /// <summary>Отклоняет объявление с обязательной причиной и уведомляет автора письмом.</summary>
    public async Task<ModerationDecision> RejectAsync(
        Guid adId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var ad = await LoadAdAsync(adId, cancellationToken);

        ad.Reject(reason, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        var author = await db.Users.FirstAsync(user => user.Id == ad.AuthorId, cancellationToken);
        await email.SendAsync(
            author.Email,
            "Объявление отклонено",
            $"Объявление «{ad.Title}» отклонено. Причина: {ad.ModerationReason}",
            cancellationToken);

        return new ModerationDecision(ad.Id, ad.Status.ToString(), false);
    }

    /// <summary>Скрывает активное объявление с обязательной причиной и уведомляет автора письмом.</summary>
    public async Task<ModerationDecision> HideAsync(
        Guid adId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var ad = await LoadAdAsync(adId, cancellationToken);

        ad.Hide(reason, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        var author = await db.Users.FirstAsync(user => user.Id == ad.AuthorId, cancellationToken);
        await email.SendAsync(
            author.Email,
            "Объявление скрыто",
            $"Объявление «{ad.Title}» скрыто. Причина: {ad.ModerationReason}",
            cancellationToken);

        return new ModerationDecision(ad.Id, ad.Status.ToString(), false);
    }

    private async Task<Ad> LoadAdAsync(Guid adId, CancellationToken cancellationToken)
        => await db.Ads.FirstOrDefaultAsync(ad => ad.Id == adId, cancellationToken)
            ?? throw new ServiceException(ServiceErrorKind.NotFound, "Объявление не найдено.");
}
