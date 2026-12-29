using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>One protocol adapter. Implementations translate a single text chunk; routing, retries and rate limits live in TranslationRouter.</summary>
    public interface ITranslationService
    {
        Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken);

        /// <summary>Returns model ids known to the endpoint. Providers without model discovery return an empty list.</summary>
        Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken);
    }
}
