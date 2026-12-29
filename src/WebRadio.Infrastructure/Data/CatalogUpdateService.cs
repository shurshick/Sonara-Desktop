using System;
using System.Threading;
using System.Threading.Tasks;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Data
{
    public sealed class CatalogUpdateService : ICatalogUpdateService
    {
        private readonly RadioBrowserClient _client;
        private readonly IStationRepository _repository;
        public CatalogUpdateService(RadioBrowserClient client, IStationRepository repository)
        { _client = client; _repository = repository; }

        public async Task<CatalogUpdateResult> UpdateAsync(CancellationToken cancellationToken)
        {
            // Вся сеть завершается до транзакции. Ошибка API не меняет локальный каталог.
            var batch = await _client.FetchAsync(cancellationToken).ConfigureAwait(false);
            if (batch.Stations.Count == 0)
                throw new InvalidOperationException("Radio Browser не вернул пригодных станций.");
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(() => _repository.UpsertRadioBrowserStations(
                batch.Stations, batch.Skipped, DateTime.UtcNow), cancellationToken).ConfigureAwait(false);
        }
    }
}
