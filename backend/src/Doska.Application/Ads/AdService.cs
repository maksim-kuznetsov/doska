using Doska.Application.Abstractions;
using Doska.Application.Common;
using Doska.Domain.Entities;
using Doska.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Doska.Application.Ads;

/// <summary>Данные для подачи или редактирования объявления.</summary>
public sealed record CreateAdCommand(
    string Title,
    string Description,
    decimal Price,
    Guid CityId,
    Guid CategoryId,
    string Contacts);

/// <summary>Фотография объявления в представлении.</summary>
public sealed record AdPhotoSummary(
    Guid Id,
    string FileName,
    string ThumbnailFileName,
    string ContentType,
    long ByteSize,
    int Width,
    int Height,
    int SortOrder);

/// <summary>Краткое представление объявления для владельца.</summary>
public sealed record AdSummary(
    Guid Id,
    string Title,
    string Description,
    decimal Price,
    Guid CityId,
    Guid CategoryId,
    string Contacts,
    string Status,
    string? ModerationReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<AdPhotoSummary> Photos,
    bool IsOwn);

/// <summary>Подача, редактирование и ведение объявлений автором.</summary>
public sealed class AdService(
    IAppDbContext db,
    IAdPhotoStorage photoStorage,
    IEmailSender emailSender,
    TimeProvider clock,
    ILogger<AdService> logger)
{
    /// <summary>Минимальное число фотографий.</summary>
    public const int MinPhotos = 1;

    /// <summary>Максимальное число фотографий.</summary>
    public const int MaxPhotos = 5;

    /// <summary>Максимальный размер фотографии в байтах.</summary>
    public const long MaxPhotoBytes = 5 * 1024 * 1024;

    /// <summary>Максимальная цена: предел колонки <c>numeric(12,2)</c>.</summary>
    public const decimal MaxPrice = 9_999_999_999.99m;

    private const int MaxTitleLength = 200;
    private const int MaxContactsLength = 500;

    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/webp",
    };

    /// <summary>
    /// Создаёт объявление с фотографиями. Статус зависит от доверия автора:
    /// без доверия — «на проверке», с доверием — сразу «активно».
    /// </summary>
    public async Task<AdSummary> CreateAsync(
        Guid authorId,
        CreateAdCommand command,
        IReadOnlyList<PhotoUpload> photos,
        CancellationToken cancellationToken = default)
    {
        var author = await RequireAuthorAsync(authorId, cancellationToken);

        if (!author.IsEmailConfirmed)
        {
            throw new ServiceException(ServiceErrorKind.Forbidden, "Подтвердите email, чтобы подать объявление.");
        }

        ValidateCommand(command);
        ValidatePhotos(photos);

        var (city, category) = await ResolveCatalogAsync(command, cancellationToken);
        var now = clock.GetUtcNow();

        if (!author.TryRegisterAdSubmission(now))
        {
            throw new ServiceException(
                ServiceErrorKind.Conflict,
                "Суточный лимит подачи исчерпан. Попробуйте снова позже.");
        }

        var ad = new Ad(
            authorId,
            category.Id,
            city.Id,
            command.Title.Trim(),
            command.Description.Trim(),
            command.Price,
            command.Contacts.Trim(),
            author.IsTrusted,
            now);

        var savedPhotos = new List<StoredPhoto>();

        try
        {
            for (var index = 0; index < photos.Count; index++)
            {
                var stored = await photoStorage.SaveAsync(ad.Id, photos[index], cancellationToken);
                savedPhotos.Add(stored);

                ad.Photos.Add(new AdPhoto(
                    ad.Id,
                    stored.FileName,
                    stored.ThumbnailFileName,
                    stored.ContentType,
                    stored.ByteSize,
                    index + 1,
                    stored.Width,
                    stored.Height,
                    now));
            }

            db.Ads.Add(ad);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            foreach (var stored in savedPhotos)
            {
                try
                {
                    await photoStorage.DeleteAsync(
                        ad.Id,
                        stored.FileName,
                        stored.ThumbnailFileName,
                        CancellationToken.None);
                }
                catch
                {
                    // Очистка не должна скрывать исходное исключение.
                }
            }

            throw;
        }

        return ToSummary(ad);
    }

    /// <summary>Возвращает собственные объявления автора со статусами и причинами.</summary>
    public async Task<IReadOnlyList<AdSummary>> GetMineAsync(
        Guid authorId,
        CancellationToken cancellationToken = default)
    {
        var ads = await db.Ads
            .Include(ad => ad.Photos)
            .Where(ad => ad.AuthorId == authorId)
            .OrderByDescending(ad => ad.CreatedAt)
            .ToListAsync(cancellationToken);

        return ads.Select(ad => ToSummary(ad, isOwn: true)).ToList();
    }

    /// <summary>
    /// Возвращает объявление: активное — любому посетителю, любое — автору или модератору.
    /// Недоступное объявление не раскрывается и выглядит как «не найдено».
    /// </summary>
    public async Task<AdSummary> GetByIdAsync(
        Guid adId,
        Guid? viewerId,
        bool canModerate,
        CancellationToken cancellationToken = default)
    {
        var ad = await VisibleAds(viewerId, canModerate)
            .Include(candidate => candidate.Photos)
            .FirstOrDefaultAsync(candidate => candidate.Id == adId, cancellationToken)
            ?? throw new ServiceException(ServiceErrorKind.NotFound, "Объявление не найдено.");

        return ToSummary(ad, isOwn: viewerId is not null && ad.AuthorId == viewerId);
    }

    /// <summary>Проверяет доступ к фотографии по тем же правилам, что и к объявлению.</summary>
    public Task<bool> CanReadPhotoAsync(
        Guid adId,
        string fileName,
        Guid? viewerId,
        bool canModerate,
        CancellationToken cancellationToken = default)
        => VisibleAds(viewerId, canModerate).AnyAsync(
            ad => ad.Id == adId && ad.Photos.Any(photo =>
                photo.FileName == fileName || photo.ThumbnailFileName == fileName),
            cancellationToken);

    private IQueryable<Ad> VisibleAds(Guid? viewerId, bool canModerate)
        => db.Ads.Where(ad =>
            (ad.Status == AdStatus.Active && ad.Author!.BlockedAt == null)
            || canModerate
            || (viewerId != null && ad.AuthorId == viewerId));

    /// <summary>Изменяет объявление автора; непроверенный автор возвращает его на проверку.</summary>
    public async Task<AdSummary> UpdateAsync(
        Guid adId,
        Guid authorId,
        CreateAdCommand command,
        CancellationToken cancellationToken = default)
    {
        var (ad, author) = await LoadOwnedAsync(adId, authorId, cancellationToken);

        if (author.IsBlocked)
        {
            throw new ServiceException(ServiceErrorKind.Forbidden, "Аккаунт заблокирован.");
        }

        ValidateCommand(command);
        var (city, category) = await ResolveCatalogAsync(command, cancellationToken);

        ad.UpdateDetails(
            command.Title.Trim(),
            command.Description.Trim(),
            command.Price,
            command.Contacts.Trim(),
            city.Id,
            category.Id,
            author.IsTrusted,
            clock.GetUtcNow());

        await db.SaveChangesAsync(cancellationToken);
        return ToSummary(ad);
    }

    /// <summary>Удаляет объявление автора вместе с файлами фотографий.</summary>
    public async Task DeleteAsync(
        Guid adId,
        Guid authorId,
        CancellationToken cancellationToken = default)
    {
        var (ad, _) = await LoadOwnedAsync(adId, authorId, cancellationToken);

        var files = ad.Photos
            .Select(photo => (photo.FileName, photo.ThumbnailFileName))
            .ToList();

        db.Ads.Remove(ad);
        await db.SaveChangesAsync(cancellationToken);

        foreach (var (fileName, thumbnailFileName) in files)
        {
            try
            {
                await photoStorage.DeleteAsync(
                    ad.Id,
                    fileName,
                    thumbnailFileName,
                    CancellationToken.None);
            }
            catch
            {
                // Строка уже удалена; сбой удаления файла не должен ломать запрос.
            }
        }
    }

    /// <summary>Отмечает активное объявление автора проданным.</summary>
    public async Task<AdSummary> MarkSoldAsync(
        Guid adId,
        Guid authorId,
        CancellationToken cancellationToken = default)
    {
        var (ad, _) = await LoadOwnedAsync(adId, authorId, cancellationToken);

        ad.MarkSold(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return ToSummary(ad);
    }

    /// <summary>Возвращает проданное объявление в продажу по уровню доверия автора.</summary>
    public async Task<AdSummary> ReturnToSaleAsync(
        Guid adId,
        Guid authorId,
        CancellationToken cancellationToken = default)
    {
        var (ad, author) = await LoadOwnedAsync(adId, authorId, cancellationToken);

        ad.ReturnToSale(author.IsTrusted, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return ToSummary(ad);
    }

    /// <summary>Продлевает активное или архивное объявление на новый срок.</summary>
    public async Task<AdSummary> RenewAsync(
        Guid adId,
        Guid authorId,
        CancellationToken cancellationToken = default)
    {
        var (ad, _) = await LoadOwnedAsync(adId, authorId, cancellationToken);

        ad.Renew(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return ToSummary(ad);
    }

    /// <summary>
    /// Архивирует активные объявления старше срока публикации. Повторный запуск
    /// не меняет уже архивные объявления.
    /// </summary>
    public async Task<int> ArchiveExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var threshold = now.AddDays(-Ad.LifetimeDays);

        return await db.Ads
            .Where(ad => ad.Status == AdStatus.Active && ad.PublishedAt <= threshold)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(ad => ad.Status, AdStatus.Archived)
                .SetProperty(ad => ad.UpdatedAt, now), cancellationToken);
    }

    /// <summary>
    /// Отправляет автору одно письмо за сутки до автоархива активного объявления.
    /// Повторный запуск не дублирует письмо: объявление с заполненным
    /// <c>ReminderSentAt</c> больше не попадает в выборку.
    /// </summary>
    public async Task<int> SendExpiryRemindersAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var windowStart = now.AddDays(-Ad.LifetimeDays);
        var windowEnd = now.AddDays(-(Ad.LifetimeDays - 1));

        var expiring = await db.Ads
            .Where(ad =>
                ad.Status == AdStatus.Active
                && ad.ReminderSentAt == null
                && ad.PublishedAt > windowStart
                && ad.PublishedAt <= windowEnd)
            .Select(ad => new { ad.Id, ad.Title, ad.PublishedAt, ad.Author!.Email })
            .ToListAsync(cancellationToken);

        var sent = 0;

        foreach (var ad in expiring)
        {
            await using var transaction = await db.BeginTransactionAsync(cancellationToken);
            var claimed = await db.Ads
                .Where(candidate => candidate.Id == ad.Id
                    && candidate.Status == AdStatus.Active
                    && candidate.PublishedAt == ad.PublishedAt
                    && candidate.ReminderSentAt == null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(candidate => candidate.ReminderSentAt, now)
                    .SetProperty(candidate => candidate.UpdatedAt, now), cancellationToken);
            if (claimed == 0)
            {
                continue;
            }

            try
            {
                await emailSender.SendAsync(
                    ad.Email,
                    "Объявление скоро будет снято с публикации",
                    $"Объявление «{ad.Title}» будет снято с публикации через сутки. Продлите его, чтобы оно осталось в ленте.",
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Не удалось отправить напоминание об объявлении {AdId}", ad.Id);
                continue;
            }

            await transaction.CommitAsync(cancellationToken);
            sent++;
        }

        return sent;
    }

    private async Task<User> RequireAuthorAsync(Guid authorId, CancellationToken cancellationToken)
    {
        var author = await db.Users.FirstOrDefaultAsync(user => user.Id == authorId, cancellationToken)
            ?? throw new ServiceException(ServiceErrorKind.Unauthorized, "Требуется вход.");

        if (author.IsBlocked)
        {
            throw new ServiceException(ServiceErrorKind.Forbidden, "Аккаунт заблокирован.");
        }

        return author;
    }

    private async Task<(Ad Ad, User Author)> LoadOwnedAsync(
        Guid adId,
        Guid authorId,
        CancellationToken cancellationToken)
    {
        var ad = await db.Ads
            .Include(candidate => candidate.Photos)
            .Include(candidate => candidate.Author)
            .FirstOrDefaultAsync(candidate => candidate.Id == adId, cancellationToken)
            ?? throw new ServiceException(ServiceErrorKind.NotFound, "Объявление не найдено.");

        if (ad.AuthorId != authorId)
        {
            throw new ServiceException(
                ServiceErrorKind.Forbidden,
                "Можно изменять только свои объявления.");
        }

        if (ad.Author is null || ad.Author.IsBlocked)
        {
            throw new ServiceException(
                ServiceErrorKind.Forbidden,
                "Аккаунт заблокирован. Обратитесь к администрации.");
        }

        return (ad, ad.Author);
    }

    private async Task<(City City, Category Category)> ResolveCatalogAsync(
        CreateAdCommand command,
        CancellationToken cancellationToken)
    {
        var city = await db.Cities.FirstOrDefaultAsync(candidate => candidate.Id == command.CityId, cancellationToken);

        if (city is null || !city.IsActive)
        {
            throw new ServiceException(ServiceErrorKind.Validation, "Город не найден или недоступен.");
        }

        var category = await db.Categories.FirstOrDefaultAsync(
            candidate => candidate.Id == command.CategoryId,
            cancellationToken);

        if (category is null || !category.IsActive || category.IsSection)
        {
            throw new ServiceException(ServiceErrorKind.Validation, "Подраздел категории не найден или недоступен.");
        }

        return (city, category);
    }

    private static void ValidateCommand(CreateAdCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Title) || command.Title.Trim().Length > MaxTitleLength)
        {
            throw new ServiceException(ServiceErrorKind.Validation, $"Заголовок обязателен и не длиннее {MaxTitleLength} символов.");
        }

        if (string.IsNullOrWhiteSpace(command.Description))
        {
            throw new ServiceException(ServiceErrorKind.Validation, "Описание обязательно.");
        }

        if (command.Price < 0)
        {
            throw new ServiceException(ServiceErrorKind.Validation, "Цена должна быть неотрицательным числом.");
        }

        if (command.Price > MaxPrice)
        {
            throw new ServiceException(
                ServiceErrorKind.Validation,
                "Цена не должна превышать 9 999 999 999,99 ₽.");
        }

        if (string.IsNullOrWhiteSpace(command.Contacts) || command.Contacts.Trim().Length > MaxContactsLength)
        {
            throw new ServiceException(ServiceErrorKind.Validation, $"Контакты обязательны и не длиннее {MaxContactsLength} символов.");
        }
    }

    private static void ValidatePhotos(IReadOnlyList<PhotoUpload> photos)
    {
        if (photos.Count is < MinPhotos or > MaxPhotos)
        {
            throw new ServiceException(
                ServiceErrorKind.Validation,
                $"Приложите от {MinPhotos} до {MaxPhotos} фотографий.");
        }

        foreach (var photo in photos)
        {
            if (!AllowedContentTypes.Contains(photo.ContentType))
            {
                throw new ServiceException(
                    ServiceErrorKind.Validation,
                    "Допустимы фотографии JPEG, PNG и WebP.");
            }

            if (photo.Length <= 0 || photo.Length > MaxPhotoBytes)
            {
                throw new ServiceException(
                    ServiceErrorKind.Validation,
                    "Размер фотографии не должен превышать 5 МБ.");
            }
        }
    }

    private static AdSummary ToSummary(Ad ad, bool isOwn = false)
        => new(
            ad.Id,
            ad.Title,
            ad.Description,
            ad.Price,
            ad.CityId,
            ad.CategoryId,
            ad.Contacts,
            ad.Status.ToString(),
            ad.ModerationReason,
            ad.CreatedAt,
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
                .ToList(),
            isOwn);
}
