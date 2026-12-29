using System.Collections.Generic;
using WebRadio.Core.Models;

namespace WebRadio.Core.Services
{
    public interface ISonaraRepository
    {
        void SetStreamUrls(string stationId, IReadOnlyList<string> urls);
        void RecordHistory(string stationId);
        IReadOnlyList<RadioStation> SearchHistory(string query);
    }
}
