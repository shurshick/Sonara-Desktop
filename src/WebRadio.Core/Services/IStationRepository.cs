using System.Collections.Generic;
using WebRadio.Core.Models;

namespace WebRadio.Core.Services
{
    public interface IStationRepository
    {
        string LastRecoveryBackupPath { get; }
        IReadOnlyList<RadioStation> InitializeAndLoad(string catalogPath);
        IReadOnlyList<RadioStation> Search(string query);
        IReadOnlyList<RadioStation> Search(string query, StationSection section);
        void SetFavorite(string stationId, bool favorite);
        RadioStation AddCustomStation(StationDraft draft);
        RadioStation UpdateCustomStation(string stationId, StationDraft draft);
        void DeleteCustomStation(string stationId);
        CatalogUpdateResult UpsertRadioBrowserStations(IReadOnlyList<RadioStation> stations, int skipped, System.DateTime updatedAtUtc);
        CatalogUpdateResult UpsertWebRadioStations(IReadOnlyList<RadioStation> stations, int skipped, System.DateTime updatedAtUtc);
        System.DateTime? GetLastCatalogUpdateUtc();
        System.DateTime? GetLastWebRadioUpdateUtc();
        UserPreferences LoadPreferences();
        void SavePreferences(UserPreferences preferences);
    }
}
