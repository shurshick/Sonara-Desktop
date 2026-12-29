using System.Threading;
using System.Threading.Tasks;
using WebRadio.Core.Models;

namespace WebRadio.Core.Services
{
    public interface ICatalogUpdateService
    {
        Task<CatalogUpdateResult> UpdateAsync(CancellationToken cancellationToken);
    }
}
