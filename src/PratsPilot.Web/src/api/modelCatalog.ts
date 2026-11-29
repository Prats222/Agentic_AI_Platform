export const fallbackModelCatalog: Record<string, string[]> = {
  Gemini: [
    'gemini-3.1-flash-lite',
    'gemini-3.5-flash',
    'gemini-2.5-pro',
  ],
  OpenRouter: ['openrouter/free'],
}

export const providerDefaults: Record<string, { model: string; baseUrl: string }> = {
  Gemini: { model: 'gemini-3.1-flash-lite', baseUrl: 'https://generativelanguage.googleapis.com/v1beta' },
  OpenRouter: { model: 'openrouter/free', baseUrl: 'https://openrouter.ai/api/v1' },
  Groq: { model: '', baseUrl: 'https://api.groq.com/openai/v1' },
  Cerebras: { model: '', baseUrl: 'https://api.cerebras.ai/v1' },
  OpenAI: { model: '', baseUrl: 'https://api.openai.com/v1' },
  Anthropic: { model: '', baseUrl: 'https://api.anthropic.com/v1' },
}

export function isPersonalProvider(provider: string) {
  return provider === 'OpenAI' || provider === 'Anthropic'
}
