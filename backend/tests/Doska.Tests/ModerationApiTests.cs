using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Doska.Application.Abstractions;
using Doska.Application.Moderation;
using Doska.Domain.Entities;
using Doska.Domain.Enums;
using Doska.Infrastructure.Persistence;
using Doska.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace Doska.Tests;

/// <summary>Сквозные сценарии модерации, жалоб и доверия через Web API.</summary>
public sealed class ModerationApiTests : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Password = "secret123";
    private const string TestAdPrefix = "Тестовое объявление ";
    private const string TestSectionPrefix = "Раздел ";
    private const string TestSubsectionPrefix = "Подраздел ";
    private const string TestCityPrefix = "Город ";

    private static readonly string[] TestUserPrefixes =
    [
        "author-",
        "plain-",
        "trusted-",
        "seller-",
        "reporter-",
        "manual-",
        "moderator-",
        "admin-",
    ];

    private readonly ApiFactory _factory;

    public ModerationApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Тесты не требуют подготовки.</summary>
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <summary>Удаляет данные, созданные тестом, чтобы не засорять локальную базу.</summary>
    public async ValueTask DisposeAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        if (!await TestDatabase.IsReachableAsync(_factory, ct))
        {
            return;
        }

        await TestDatabase.WithContextAsync(_factory, async db =>
        {
            db.AdComplaints.RemoveRange(
                db.AdComplaints.Where(complaint => complaint.Ad!.Title.StartsWith(TestAdPrefix)));
            db.Ads.RemoveRange(db.Ads.Where(ad => ad.Title.StartsWith(TestAdPrefix)));
            await db.SaveChangesAsync(ct);

            db.Categories.RemoveRange(
                db.Categories.Where(category => category.Name.StartsWith(TestSubsectionPrefix)));
            db.Categories.RemoveRange(
                db.Categories.Where(category => category.Name.StartsWith(TestSectionPrefix)));
            db.Cities.RemoveRange(db.Cities.Where(city => city.Name.StartsWith(TestCityPrefix)));
            await db.SaveChangesAsync(ct);

            foreach (var prefix in TestUserPrefixes)
            {
                db.Users.RemoveRange(db.Users.Where(user => user.Email.StartsWith(prefix)));
            }

            await db.SaveChangesAsync(ct);
        });
    }

    [Fact]
    public async Task Anonymous_cannot_open_moderation_queue()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/moderation/queue", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Regular_user_is_forbidden_in_moderation_queue()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var client = _factory.CreateClient();
        await RegisterAsync(client, UniqueEmail("plain"), ct);

        var response = await client.GetAsync("/api/moderation/queue", ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Approve_publishes_ad_and_third_approval_grants_trust()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var author = _factory.CreateClient();
        var authorEmail = UniqueEmail("author");
        var authorUser = await RegisterAsync(author, authorEmail, ct);
        await ConfirmEmailAsync(authorEmail);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        for (var index = 0; index < User.TrustThreshold; index++)
        {
            var ad = await CreateAdAsync(author, ct);
            Assert.Equal("OnModeration", ad.Status);

            if (index == 0)
            {
                var queue = await moderator.GetFromJsonAsync<List<QueuePayload>>("/api/moderation/queue", ct);
                var queued = Assert.Single(queue!, item => item.Id == ad.Id);

                Assert.Equal("Описание объявления", queued.Description);
                Assert.Equal(1000m, queued.Price);
                Assert.StartsWith("Город ", queued.CityName);
                Assert.StartsWith("Подраздел ", queued.CategoryName);
                Assert.Equal("+7 900 111-22-33", queued.Contacts);
                Assert.Equal(authorEmail, queued.AuthorEmail);
                Assert.False(queued.AuthorIsTrusted);
                Assert.Equal(0, queued.AuthorApprovedAdsCount);

                var photo = Assert.Single(queued.Photos);
                Assert.Contains($"/api/media/photos/{ad.Id}/", photo.Url);
            }

            var response = await moderator.PostJsonAsync($"/api/moderation/ads/{ad.Id}/approve", null, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var decision = await response.Content.ReadFromJsonAsync<DecisionPayload>(ct);
            Assert.Equal("Active", decision!.Status);
        }

        var trusted = await TestDatabase.WithContextAsync(
            _factory,
            db => db.Users.Where(user => user.Id == authorUser.Id).Select(user => user.IsTrusted).FirstAsync(ct));

        Assert.True(trusted);

        var publishedImmediately = await CreateAdAsync(author, ct);
        Assert.Equal("Active", publishedImmediately.Status);
    }

    [Fact]
    public async Task Repeat_approval_after_edits_does_not_count_towards_trust_again()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var author = _factory.CreateClient();
        var authorUser = await RegisterAsync(author, UniqueEmail("author"), ct);
        await ConfirmEmailAsync(authorUser.Email);
        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);
        var ad = await CreateAdAsync(author, ct);
        var stored = await TestDatabase.WithContextAsync(_factory, db =>
            db.Ads.SingleAsync(item => item.Id == ad.Id, ct));
        var approveUrl = $"/api/moderation/ads/{ad.Id}/approve";
        Assert.Equal(HttpStatusCode.OK, (await moderator.PostJsonAsync(approveUrl, null, ct)).StatusCode);

        for (var index = 0; index < 2; index++)
        {
            var updated = await author.PutJsonAsync($"/api/ads/{ad.Id}", new
            {
                title = $"{TestAdPrefix}{ad.Id}-{index}",
                description = "Изменённое описание",
                price = 1000m,
                stored.CityId,
                stored.CategoryId,
                stored.Contacts,
            }, ct);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            var decision = await moderator.PostJsonAsync(approveUrl, null, ct);
            Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        }

        var account = await TestDatabase.WithContextAsync(_factory, db =>
            db.Users.AsNoTracking().SingleAsync(user => user.Id == authorUser.Id, ct));
        Assert.Equal(1, account.ApprovedAdsCount);
        Assert.False(account.IsTrusted);
    }

    [Fact]
    public async Task A_stale_moderator_cannot_overwrite_a_committed_decision()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var author = _factory.CreateClient();
        var authorUser = await RegisterAsync(author, UniqueEmail("author"), ct);
        await ConfirmEmailAsync(authorUser.Email);
        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);
        var ad = await CreateAdAsync(author, ct);

        await TestDatabase.WithServicesAsync(_factory, async provider =>
        {
            var staleContext = provider.GetRequiredService<AppDbContext>();
            await staleContext.Ads.SingleAsync(item => item.Id == ad.Id, ct);
            var reject = await moderator.PostJsonAsync(
                $"/api/moderation/ads/{ad.Id}/reject", new { reason = "Причина" }, ct);
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);

            var service = provider.GetRequiredService<ModerationService>();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ApproveAsync(ad.Id, ct));
            return 0;
        });

        var approve = await moderator.PostJsonAsync($"/api/moderation/ads/{ad.Id}/approve", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);

        var decision = await TestDatabase.WithContextAsync(_factory, db => db.Ads
            .Where(item => item.Id == ad.Id)
            .Select(item => new { item.Status, item.Author!.ApprovedAdsCount })
            .SingleAsync(ct));
        Assert.Equal(AdStatus.Rejected, decision.Status);
        Assert.Equal(0, decision.ApprovedAdsCount);
    }

    [Fact]
    public async Task Reject_requires_reason_and_notifies_author()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;
        _factory.Emails.Clear();

        using var author = _factory.CreateClient();
        var authorEmail = UniqueEmail("author");
        await RegisterAsync(author, authorEmail, ct);
        await ConfirmEmailAsync(authorEmail);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        var ad = await CreateAdAsync(author, ct);

        var withoutReason = await moderator.PostJsonAsync(
            $"/api/moderation/ads/{ad.Id}/reject",
            new { reason = "   " },
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, withoutReason.StatusCode);

        var rejected = await moderator.PostJsonAsync(
            $"/api/moderation/ads/{ad.Id}/reject",
            new { reason = "Не по теме раздела" },
            ct);
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

        var stored = await TestDatabase.WithContextAsync(
            _factory,
            db => db.Ads.Where(candidate => candidate.Id == ad.Id)
                .Select(candidate => new { candidate.Status, candidate.ModerationReason })
                .FirstAsync(ct));

        Assert.Equal(AdStatus.Rejected, stored.Status);
        Assert.Equal("Не по теме раздела", stored.ModerationReason);
        Assert.Contains(
            _factory.Emails.Messages,
            message => message.Email == authorEmail && message.Subject.Contains("отклонено"));
    }

    [Fact]
    public async Task Hide_hides_active_ad_and_notifies_author()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;
        _factory.Emails.Clear();

        using var author = _factory.CreateClient();
        var authorEmail = UniqueEmail("trusted");
        await RegisterAsync(author, authorEmail, ct);
        await ConfirmEmailAsync(authorEmail);
        await SetTrustAsync(authorEmail, true);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        var ad = await CreateAdAsync(author, ct);
        Assert.Equal("Active", ad.Status);

        var withoutReason = await moderator.PostJsonAsync(
            $"/api/moderation/ads/{ad.Id}/hide",
            new { reason = string.Empty },
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, withoutReason.StatusCode);

        var hidden = await moderator.PostJsonAsync(
            $"/api/moderation/ads/{ad.Id}/hide",
            new { reason = "Нарушение правил" },
            ct);
        Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);

        var status = await TestDatabase.WithContextAsync(
            _factory,
            db => db.Ads.Where(candidate => candidate.Id == ad.Id).Select(candidate => candidate.Status).FirstAsync(ct));

        Assert.Equal(AdStatus.Hidden, status);
        Assert.Contains(
            _factory.Emails.Messages,
            message => message.Email == authorEmail && message.Subject.Contains("скрыто"));
    }

    [Fact]
    public async Task Anonymous_cannot_open_expired_list()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/moderation/expired", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Regular_user_is_forbidden_in_expired_list()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var client = _factory.CreateClient();
        await RegisterAsync(client, UniqueEmail("plain"), ct);

        var response = await client.GetAsync("/api/moderation/expired", ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Expired_list_shows_only_archived_ads_newest_first()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        var olderId = await CreateAdWithStatusAsync(
            $"{TestAdPrefix}старое-{Guid.NewGuid():N}",
            DateTimeOffset.UtcNow.AddDays(-30),
            AdStatus.Archived);
        var newerPublished = DateTimeOffset.UtcNow.AddDays(-8);
        var newerId = await CreateAdWithStatusAsync(
            $"{TestAdPrefix}новое-{Guid.NewGuid():N}",
            newerPublished,
            AdStatus.Archived);
        var activeId = await CreateAdWithStatusAsync(
            $"{TestAdPrefix}активное-{Guid.NewGuid():N}",
            DateTimeOffset.UtcNow.AddDays(-1),
            AdStatus.Active);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        var list = await moderator.GetFromJsonAsync<List<ExpiredPayload>>("/api/moderation/expired", ct);

        var ids = list!.Select(item => item.Id).ToList();
        Assert.Contains(olderId, ids);
        Assert.Contains(newerId, ids);
        Assert.DoesNotContain(activeId, ids);
        Assert.True(
            ids.IndexOf(newerId) < ids.IndexOf(olderId),
            "Свежие объявления должны идти раньше старых.");

        var item = Assert.Single(list!, candidate => candidate.Id == newerId);
        Assert.Equal("Описание объявления", item.Description);
        Assert.Equal(1000m, item.Price);
        Assert.StartsWith("Город ", item.CityName);
        Assert.StartsWith("Подраздел ", item.CategoryName);
        Assert.Equal("+7 900 111-22-33", item.Contacts);
        Assert.StartsWith("author-", item.AuthorEmail);
        Assert.Equal(newerPublished, item.PublishedAt, TimeSpan.FromSeconds(1));

        var photo = Assert.Single(item.Photos);
        Assert.Contains($"/api/media/photos/{newerId}/", photo.Url);
    }

    [Fact]
    public async Task Return_publishes_expired_ad_and_removes_it_from_list()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        var adId = await CreateAdWithStatusAsync(
            $"{TestAdPrefix}{Guid.NewGuid():N}",
            DateTimeOffset.UtcNow.AddDays(-10),
            AdStatus.Archived);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        var before = await moderator.GetFromJsonAsync<List<ExpiredPayload>>("/api/moderation/expired", ct);
        Assert.Contains(adId, before!.Select(item => item.Id));

        var returned = await moderator.PostJsonAsync($"/api/moderation/ads/{adId}/return", null, ct);
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);

        var payload = await returned.Content.ReadFromJsonAsync<ReturnPayload>(ct);
        Assert.Equal("Active", payload!.Status);

        var stored = await TestDatabase.WithContextAsync(_factory, db => db.Ads
            .Where(ad => ad.Id == adId)
            .Select(ad => new { ad.Status, ad.PublishedAt, ad.ReminderSentAt })
            .FirstAsync(ct));

        Assert.Equal(AdStatus.Active, stored.Status);
        Assert.True(
            stored.PublishedAt > DateTimeOffset.UtcNow.AddMinutes(-5),
            "Срок публикации должен быть обновлён на текущий момент.");
        Assert.Null(stored.ReminderSentAt);

        var after = await moderator.GetFromJsonAsync<List<ExpiredPayload>>("/api/moderation/expired", ct);
        Assert.DoesNotContain(adId, after!.Select(item => item.Id));
    }

    [Fact]
    public async Task Return_rejects_ad_that_is_not_archived()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var author = _factory.CreateClient();
        var authorEmail = UniqueEmail("trusted");
        await RegisterAsync(author, authorEmail, ct);
        await ConfirmEmailAsync(authorEmail);
        await SetTrustAsync(authorEmail, true);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        var active = await CreateAdAsync(author, ct);
        Assert.Equal("Active", active.Status);

        var response = await moderator.PostJsonAsync($"/api/moderation/ads/{active.Id}/return", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        var status = await TestDatabase.WithContextAsync(_factory, db => db.Ads
            .Where(candidate => candidate.Id == active.Id)
            .Select(candidate => candidate.Status)
            .FirstAsync(ct));

        Assert.Equal(AdStatus.Active, status);
    }

    [Fact]
    public async Task Regular_user_cannot_return_expired_ad()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        var adId = await CreateAdWithStatusAsync(
            $"{TestAdPrefix}{Guid.NewGuid():N}",
            DateTimeOffset.UtcNow.AddDays(-5),
            AdStatus.Archived);

        using var client = _factory.CreateClient();
        await RegisterAsync(client, UniqueEmail("plain"), ct);

        var response = await client.PostJsonAsync($"/api/moderation/ads/{adId}/return", null, ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Complaints_prevent_duplicates_and_can_hide_ad()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var author = _factory.CreateClient();
        var authorEmail = UniqueEmail("seller");
        await RegisterAsync(author, authorEmail, ct);
        await ConfirmEmailAsync(authorEmail);
        await SetTrustAsync(authorEmail, true);

        var ad = await CreateAdAsync(author, ct);
        Assert.Equal("Active", ad.Status);

        using var reporter = _factory.CreateClient();
        var reporterEmail = UniqueEmail("reporter");
        await RegisterAsync(reporter, reporterEmail, ct);
        await ConfirmEmailAsync(reporterEmail);

        var filed = await reporter.PostJsonAsync("/api/complaints", new { adId = ad.Id, reason = "Подозрительно" }, ct);
        Assert.Equal(HttpStatusCode.NoContent, filed.StatusCode);

        var duplicate = await reporter.PostJsonAsync("/api/complaints", new { adId = ad.Id, reason = "Ещё раз" }, ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var ownAd = await author.PostJsonAsync("/api/complaints", new { adId = ad.Id, reason = "Своё" }, ct);
        Assert.Equal(HttpStatusCode.Forbidden, ownAd.StatusCode);

        using var secondReporter = _factory.CreateClient();
        var secondEmail = UniqueEmail("reporter");
        await RegisterAsync(secondReporter, secondEmail, ct);
        await ConfirmEmailAsync(secondEmail);

        var secondFiled = await secondReporter.PostJsonAsync(
            "/api/complaints",
            new { adId = ad.Id, reason = "Обман покупателя" },
            ct);
        Assert.Equal(HttpStatusCode.NoContent, secondFiled.StatusCode);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        var queue = await moderator.GetFromJsonAsync<List<ComplaintPayload>>("/api/complaints/queue", ct);
        var complaintsForAd = queue!.Where(item => item.AdId == ad.Id).ToList();
        Assert.Equal(2, complaintsForAd.Count);

        var complaint = complaintsForAd.Single(item => item.AuthorEmail == reporterEmail);
        Assert.Equal("Подозрительно", complaint.Reason);
        Assert.Equal("Описание объявления", complaint.AdDescription);
        Assert.Equal(1000m, complaint.AdPrice);
        Assert.StartsWith("Город ", complaint.AdCityName);
        Assert.StartsWith("Подраздел ", complaint.AdCategoryName);
        Assert.Equal("+7 900 111-22-33", complaint.AdContacts);
        Assert.Equal("Active", complaint.AdStatus);
        Assert.Equal(authorEmail, complaint.AdAuthorEmail);
        Assert.Equal(2, complaint.OpenComplaintsCount);

        var adPhoto = Assert.Single(complaint.AdPhotos);
        Assert.Contains($"/api/media/photos/{ad.Id}/", adPhoto.Url);

        _factory.Emails.FailNextDeliveryTo(authorEmail);
        var failed = await moderator.PostJsonAsync(
            $"/api/complaints/{complaint.Id}/resolve",
            new { hideAd = true, hideReason = "Правила нарушены" },
            ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        var stillOpen = await moderator.GetFromJsonAsync<List<ComplaintPayload>>("/api/complaints/queue", ct);
        Assert.Equal("Active", Assert.Single(stillOpen!, item => item.Id == complaint.Id).AdStatus);

        var resolved = await moderator.PostJsonAsync(
            $"/api/complaints/{complaint.Id}/resolve",
            new { hideAd = true, hideReason = "Правила нарушены" },
            ct);
        Assert.Equal(HttpStatusCode.NoContent, resolved.StatusCode);

        var status = await TestDatabase.WithContextAsync(
            _factory,
            db => db.Ads.Where(candidate => candidate.Id == ad.Id).Select(candidate => candidate.Status).FirstAsync(ct));
        Assert.Equal(AdStatus.Hidden, status);
        Assert.Single(
            _factory.Emails.Messages,
            message => message.Email == authorEmail && message.Subject == "Объявление скрыто");

        var again = await moderator.PostJsonAsync(
            $"/api/complaints/{complaint.Id}/resolve",
            new { hideAd = false },
            ct);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Manual_trust_grant_and_revoke_changes_publication()
    {
        await EnsureDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;

        using var author = _factory.CreateClient();
        var authorEmail = UniqueEmail("manual");
        var authorUser = await RegisterAsync(author, authorEmail, ct);
        await ConfirmEmailAsync(authorEmail);

        using var moderator = _factory.CreateClient();
        await LoginAsync(moderator, await CreateStaffAsync(UserRole.Moderator), ct);

        var grant = await moderator.PostJsonAsync($"/api/users/{authorUser.Id}/trust", null, ct);
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

        var published = await CreateAdAsync(author, ct);
        Assert.Equal("Active", published.Status);

        var revoke = await moderator.DeleteWithCsrfAsync($"/api/users/{authorUser.Id}/trust", ct);
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);

        var onModeration = await CreateAdAsync(author, ct);
        Assert.Equal("OnModeration", onModeration.Status);
    }

    private async Task EnsureDatabaseAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        if (!await TestDatabase.IsReachableAsync(_factory, ct))
        {
            Assert.Skip(TestDatabase.SkipReason);
        }
    }

    private static string UniqueEmail(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.com";

    private async Task<UserPayload> RegisterAsync(HttpClient client, string email, CancellationToken cancellationToken)
    {
        var response = await client.PostJsonAsync(
            "/api/auth/register",
            new { email, password = Password },
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<UserPayload>(cancellationToken))!;
    }

    private async Task LoginAsync(HttpClient client, string email, CancellationToken cancellationToken)
    {
        var response = await client.PostJsonAsync(
            "/api/auth/login",
            new { email, password = Password },
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task ConfirmEmailAsync(string email)
    {
        await TestDatabase.WithContextAsync(_factory, async db =>
        {
            var user = await db.Users.FirstAsync(candidate => candidate.Email == email);
            user.ConfirmEmail(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        });
    }

    private async Task SetTrustAsync(string email, bool trusted)
    {
        await TestDatabase.WithContextAsync(_factory, async db =>
        {
            var user = await db.Users.FirstAsync(candidate => candidate.Email == email);

            if (trusted)
            {
                user.GrantTrust(DateTimeOffset.UtcNow);
            }
            else
            {
                user.RevokeTrust(DateTimeOffset.UtcNow);
            }

            await db.SaveChangesAsync();
        });
    }

    private async Task<string> CreateStaffAsync(UserRole role)
    {
        var email = UniqueEmail(role.ToString().ToLowerInvariant());

        await TestDatabase.WithServicesAsync(_factory, async provider =>
        {
            var db = provider.GetRequiredService<AppDbContext>();
            var passwordHasher = provider.GetRequiredService<IPasswordHasher>();

            db.Users.Add(TestData.CreateUser(
                email,
                role,
                passwordHash: passwordHasher.Hash(Password)));

            await db.SaveChangesAsync();
            return 0;
        });

        return email;
    }

    private async Task<(Guid CityId, Guid CategoryId)> EnsureCatalogAsync()
        => await TestDatabase.WithContextAsync(_factory, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N");
            var section = TestData.CreateSection($"Раздел {suffix}");
            db.Categories.Add(section);
            await db.SaveChangesAsync();

            var subsection = TestData.CreateSubsection(section, $"Подраздел {suffix}");
            var city = TestData.CreateCity($"Город {suffix}");
            db.Categories.Add(subsection);
            db.Cities.Add(city);
            await db.SaveChangesAsync();

            return (city.Id, subsection.Id);
        });

    private async Task<Guid> CreateAdWithStatusAsync(
        string title,
        DateTimeOffset publishedAt,
        AdStatus status)
        => await TestDatabase.WithServicesAsync(_factory, async provider =>
        {
            var ct = TestContext.Current.CancellationToken;
            var db = provider.GetRequiredService<AppDbContext>();
            var passwordHasher = provider.GetRequiredService<IPasswordHasher>();
            var suffix = Guid.NewGuid().ToString("N");

            var section = TestData.CreateSection($"Раздел {suffix}");
            db.Categories.Add(section);
            await db.SaveChangesAsync(ct);

            var subsection = TestData.CreateSubsection(section, $"Подраздел {suffix}");
            var city = TestData.CreateCity($"Город {suffix}");
            var author = TestData.CreateUser(
                $"author-{suffix}@example.com",
                passwordHash: passwordHasher.Hash(Password));

            db.Categories.Add(subsection);
            db.Cities.Add(city);
            db.Users.Add(author);
            await db.SaveChangesAsync(ct);

            var ad = TestData.CreateAd(
                author.Id,
                subsection.Id,
                city.Id,
                title,
                description: "Описание объявления",
                contacts: "+7 900 111-22-33",
                status: status,
                publishedAt: publishedAt);

            ad.MarkReminderSent(DateTimeOffset.UtcNow);
            db.Ads.Add(ad);
            await db.SaveChangesAsync(ct);

            db.AdPhotos.Add(TestData.CreatePhoto(ad.Id));
            await db.SaveChangesAsync(ct);

            return ad.Id;
        });

    private async Task<AdPayload> CreateAdAsync(HttpClient client, CancellationToken cancellationToken)
    {        var (cityId, categoryId) = await EnsureCatalogAsync();

        using var content = new MultipartFormDataContent
        {
            { new StringContent($"Тестовое объявление {Guid.NewGuid():N}"), "title" },
            { new StringContent("Описание объявления"), "description" },
            { new StringContent(1000m.ToString(CultureInfo.InvariantCulture)), "price" },
            { new StringContent(cityId.ToString()), "cityId" },
            { new StringContent(categoryId.ToString()), "categoryId" },
            { new StringContent("+7 900 111-22-33"), "contacts" },
        };

        var photo = new ByteArrayContent(TestImage);
        photo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        content.Add(photo, "photos", "photo.png");

        var response = await client.PostContentAsync("/api/ads", content, cancellationToken);

        if (response.StatusCode != HttpStatusCode.Created)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            Assert.Fail($"Создание объявления вернуло {(int)response.StatusCode}: {body}");
        }

        return (await response.Content.ReadFromJsonAsync<AdPayload>(cancellationToken))!;
    }

    private static readonly byte[] TestImage = CreateTestImage();

    private static byte[] CreateTestImage()
    {
        using var bitmap = new SKBitmap(8, 8);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(0x00, 0xAA, 0xFF));
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed record UserPayload(Guid Id, string Email, string Role, bool IsTrusted, bool IsEmailConfirmed);

    private sealed record AdPayload(Guid Id, string Status, string? ModerationReason);

    private sealed record QueuePayload(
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
        List<PhotoPayload> Photos);

    private sealed record PhotoPayload(
        Guid Id,
        string Url,
        string ThumbnailUrl,
        string ContentType,
        long ByteSize,
        int Width,
        int Height,
        int SortOrder);

    private sealed record DecisionPayload(Guid AdId, string Status, bool TrustGranted);

    private sealed record ComplaintPayload(
        Guid Id,
        Guid AdId,
        string AdTitle,
        string AdDescription,
        decimal AdPrice,
        string AdCityName,
        string AdCategoryName,
        string AdContacts,
        string AdStatus,
        string AdAuthorEmail,
        List<PhotoPayload> AdPhotos,
        string AuthorEmail,
        string Reason,
        int OpenComplaintsCount,
        DateTimeOffset CreatedAt);

    private sealed record ExpiredPayload(
        Guid Id,
        string Title,
        string Description,
        decimal Price,
        string CityName,
        string CategoryName,
        string Contacts,
        string AuthorEmail,
        DateTimeOffset PublishedAt,
        List<PhotoPayload> Photos);

    private sealed record ReturnPayload(Guid AdId, string Status, DateTimeOffset PublishedAt);
}
