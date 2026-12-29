using WebRadio.Core.Models;

namespace WebRadio.Core.Services
{
    public interface IStationDialogs
    {
        StationDraft Edit(StationDraft initial, bool isNew);
        bool ConfirmDelete(RadioStation station);
    }
}
