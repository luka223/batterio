using Batterio.Core;

namespace Batterio.Core.Abstractions;

public interface IUserSettingsStore
{
    string FilePath { get; }

    /// <summary>
    /// Why the latest <see cref="LoadAsync"/> returned the defaults although a settings file exists (unreadable, damaged or from an
    /// unsupported version), or null when it loaded, or when there was no file yet.
    /// </summary>
    string? LastLoadError => null;

    Task<UserSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(UserSettings settings, CancellationToken cancellationToken = default);
}
