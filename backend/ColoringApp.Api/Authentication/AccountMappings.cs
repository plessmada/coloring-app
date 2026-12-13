using Microsoft.EntityFrameworkCore;

namespace ColoringApp.Api.Authentication;

internal static class AccountMappings
{
    public static void MapAccounts(this ModelBuilder modelBuilder)
    {
        var account = modelBuilder.Entity<Account>().ToTable("accounts");
        account.HasKey(row => row.Id);
        account.HasIndex(row => row.NormalizedEmail).IsUnique();
        account.Property(row => row.Id).HasColumnName("id");
        account.Property(row => row.Email).HasColumnName("email");
        account.Property(row => row.NormalizedEmail).HasColumnName("normalized_email");
        account.Property(row => row.CreatedAt).HasColumnName("created_at");

        var challenge = modelBuilder.Entity<LoginChallenge>().ToTable("login_challenges");
        challenge.HasKey(row => row.Id);
        challenge.HasIndex(row => row.NormalizedEmail).IsUnique();
        challenge.HasIndex(row => row.ExpiresAt).HasDatabaseName("login_challenges_expiry");
        challenge.Property(row => row.Id).HasColumnName("id");
        challenge.Property(row => row.Email).HasColumnName("email");
        challenge.Property(row => row.NormalizedEmail).HasColumnName("normalized_email");
        challenge.Property(row => row.Verifier).HasColumnName("verifier");
        challenge.Property(row => row.ExpiresAt).HasColumnName("expires_at");
        challenge.Property(row => row.ResendAt).HasColumnName("resend_at");
        challenge.Property(row => row.Attempts).HasColumnName("attempts");
        challenge.Property(row => row.State).HasColumnName("state").HasConversion<string>();

        var session = modelBuilder.Entity<AccountSession>().ToTable("account_sessions");
        session.HasKey(row => row.Id);
        session.HasIndex(row => row.ExpiresAt).HasDatabaseName("account_sessions_expiry");
        session.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
        session.Property(row => row.Id).HasColumnName("id");
        session.Property(row => row.UserId).HasColumnName("user_id");
        session.Property(row => row.CreatedAt).HasColumnName("created_at");
        session.Property(row => row.ExpiresAt).HasColumnName("expires_at");
    }
}
