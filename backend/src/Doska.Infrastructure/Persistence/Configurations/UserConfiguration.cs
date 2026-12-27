using Doska.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Doska.Infrastructure.Persistence.Configurations;

/// <summary>Отображение пользователя: уникальная почта и ограничение на значения роли.</summary>
public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users", table => table.HasCheckConstraint(
            "ck_users_role",
            "role IN ('User', 'Moderator', 'Admin')"));

        builder.HasKey(user => user.Id);

        builder.Property(user => user.Email).HasMaxLength(320).IsRequired();
        builder.Property(user => user.PasswordHash).HasMaxLength(200).IsRequired();
        builder.Property(user => user.PasswordVersion).IsConcurrencyToken();
        builder.Property(user => user.HasPassword).IsRequired();
        builder.Property(user => user.GoogleSubject).HasMaxLength(255);
        builder.Property(user => user.DisplayName).HasMaxLength(100);
        builder.Property(user => user.Contacts).HasMaxLength(500);
        builder.Property(user => user.IsTrusted).IsConcurrencyToken();
        builder.Property(user => user.IsEmailConfirmed).IsConcurrencyToken();
        builder.Property(user => user.ApprovedAdsCount).IsConcurrencyToken();
        builder.Property(user => user.RecentAdSubmissions)
            .HasColumnType("timestamp with time zone[]")
            .HasDefaultValueSql("ARRAY[]::timestamp with time zone[]")
            .IsConcurrencyToken();
        builder.Property(user => user.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(user => user.BlockedAt).HasColumnType("timestamp with time zone").IsConcurrencyToken();
        builder.Property(user => user.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(user => user.UpdatedAt).HasColumnType("timestamp with time zone").IsRequired();

        builder.HasIndex(user => user.Email).IsUnique();
        builder.HasIndex(user => user.GoogleSubject).IsUnique();
    }
}
