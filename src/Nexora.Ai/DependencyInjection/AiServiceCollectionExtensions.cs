using Microsoft.Extensions.DependencyInjection;
using Nexora.Ai.Providers;
using Nexora.Ai.Security;
using Nexora.Ai.Settings;
using Nexora.Core.Abstractions;

namespace Nexora.Ai.DependencyInjection;

/// <summary>
/// Registers local Ollama, optional direct Groq API, DPAPI secret protection, and routing language model services.
/// </summary>
public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddNexoraAi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<IAiSettingsService, AiSettingsService>();
        services.AddSingleton<IOllamaModelManager, OllamaModelManager>();
        services.AddSingleton<OllamaChatLanguageModel>();
        services.AddSingleton<GroqLanguageModel>();
        services.AddSingleton<OpenRouterLanguageModel>();
        services.AddSingleton<G4fLanguageModel>();
        services.AddSingleton<ILanguageModel, RoutingLanguageModel>();

        return services;
    }
}
