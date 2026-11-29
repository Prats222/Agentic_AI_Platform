import type { CreateWorkflowStepRequest, WorkflowStep } from './types'

export type DraftKind = 'agents' | 'tool' | 'workflow'
export type CatalogItem = { id: string; kind: 'agent' | 'tool' | 'workflow'; name: string; details: string }
export type AgentDraft = { name: string; role: string; goal: string; instructions: string; expectedOutput: string; toolIds: string[] }
export type ToolDraft = { name: string; description: string; script: string; schema: string; requiredSecrets: string[]; sample: string; generatedByModel?: string }
export type Draft =
  | { kind: 'agents'; agents: AgentDraft[] }
  | { kind: 'tool'; tool: ToolDraft }
  | { kind: 'workflow'; name: string; description: string; steps: CreateWorkflowStepRequest[] }

function object(value: unknown): Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('The model returned an invalid draft.')
  return value as Record<string, unknown>
}

function field(value: unknown, limit: number, label: string) {
  if (typeof value !== 'string' || !value.trim() || value.trim().length > limit) {
    throw new Error(`The draft needs a valid ${label} (up to ${limit} characters). Try generating it again.`)
  }
  return value.trim()
}

export async function parseDraft(
  kind: DraftKind, raw: unknown, count: number, items: CatalogItem[],
  includeTools: boolean, getWorkflowSteps: (id: string) => Promise<WorkflowStep[]>,
  requiredToolIds: string[] = [],
): Promise<Draft> {
  const draft = object(raw)
  if (typeof draft.error === 'string' && draft.error.trim()) throw new Error(draft.error.slice(0, 1000))
  if (kind === 'agents') {
    if (!Array.isArray(draft.agents) || draft.agents.length !== count) throw new Error(`The model did not return exactly ${count} agents. Try generating again.`)
    return {
      kind, agents: draft.agents.map((entry) => {
        const item = object(entry)
        const ids = Array.isArray(item.toolIds) ? item.toolIds as unknown[] : []
        if (ids.some((id) => !items.some((tool) => tool.kind === 'tool' && tool.id === id))) {
          throw new Error('The model suggested a tool that is not in your catalog. Try generating again.')
        }
        return {
          name: field(item.name, 150, 'name'),
          role: field(item.role, 150, 'role'),
          goal: field(item.goal, 2000, 'goal'),
          instructions: field(item.instructions, 8000, 'instructions'),
          expectedOutput: field(item.expectedOutput, 2000, 'expected output'),
          toolIds: [...new Set(ids as string[])],
        }
      }),
    }
  }
  if (kind === 'tool') {
    const schema = object(draft.inputSchema)
    if (schema.type !== 'object') throw new Error('The generated input schema must describe a JSON object.')
    const sample = object(draft.sampleInput)
    const requiredSecrets = draft.requiredSecrets
    if (!Array.isArray(requiredSecrets) || requiredSecrets.some((key) => typeof key !== 'string' || !/^[\w.-]{1,80}$/.test(key))) {
      throw new Error('The model returned invalid secret names.')
    }
    return { kind, tool: {
      name: field(draft.name, 150, 'name'),
      description: field(draft.description, 1000, 'description'),
      script: field(draft.pythonScript, 65535, 'Python script'),
      schema: JSON.stringify(schema, null, 2),
      sample: JSON.stringify(sample, null, 2),
      requiredSecrets: [...new Set(requiredSecrets as string[])],
      generatedByModel: typeof draft.generatedByModel === 'string' ? draft.generatedByModel : undefined,
    } }
  }

  if (!Array.isArray(draft.steps) || !draft.steps.length || draft.steps.length > 20) {
    throw new Error('The model did not produce a usable workflow sequence.')
  }
  const steps: CreateWorkflowStepRequest[] = []
  for (const choice of draft.steps as unknown[]) {
    const { kind: stepKind, id, input } = object(choice)
    const item = items.find((candidate) => candidate.kind === stepKind && candidate.id === id)
    if (!item || (item.kind === 'tool' && !includeTools)) {
      throw new Error('The draft references an unavailable artifact. Try generating again.')
    }
    if (item.kind === 'workflow') {
      steps.push(...copyWorkflowSteps(await getWorkflowSteps(item.id), steps.length, includeTools))
    } else {
      const followsAgent = steps.at(-1)?.stepType === 'Agent'
      if (input === 'agentJson' && (item.kind !== 'tool' || !followsAgent)) {
        throw new Error('The draft expects JSON from an agent, but the step immediately before it is not an agent.')
      }
      const toolHandoff = item.kind === 'tool' && followsAgent
        && (input === 'agentJson' || (input !== 'original' && requiredToolIds.includes(item.id)))
      steps.push({
        name: item.name, order: steps.length + 1, stepType: item.kind === 'agent' ? 'Agent' : 'Tool',
        agentId: item.kind === 'agent' ? item.id : undefined, toolId: item.kind === 'tool' ? item.id : undefined,
        inputMappingJson: toolHandoff ? '{"unwrapAgentJson":true}' : input === 'original' ? '{"source":"original"}' : '{}',
        configurationJson: '{}', continueOnError: false,
      })
    }
  }
  if (steps.length === 0 || steps.length > 40) throw new Error('A workflow draft must have 1 to 40 runnable steps.')
  if (requiredToolIds.some((id) => steps.filter((step) => step.stepType === 'Tool' && step.toolId === id).length !== 1)) {
    throw new Error('The workflow draft must include each required tool exactly once.')
  }
  return { kind, name: field(draft.name, 150, 'name'), description: field(draft.description, 1000, 'description'), steps }
}

type ToolCandidate = { id: string; name: string; description?: string | null }
const writeAction = '(?:upload|publish|submit|send|post|save|commit|sync|export|push|create|update)'
const genericWords = new Set(['the', 'and', 'for', 'with', 'from', 'into', 'tool', 'using', 'then', 'this', 'that'])

function words(value: string): string[] {
  return value.toLowerCase().match(/[a-z0-9]+/g) ?? []
}

export function rankWorkflowTools<T extends ToolCandidate>(tools: T[], prompt: string, requiredIds: string[]): T[] {
  const requestWords = new Set(words(prompt).filter((word) => word.length >= 3 && !genericWords.has(word)))
  const score = (tool: T) => {
    const title = new Set(words(tool.name))
    const description = new Set(words(tool.description ?? ''))
    return Array.from(requestWords).reduce((total, word) => total + (title.has(word) ? 3 : description.has(word) ? 1 : 0), 0)
  }
  const required = new Set(requiredIds)
  return tools.map((tool) => ({ tool, rank: score(tool) }))
    .sort((a, b) => Number(required.has(b.tool.id)) - Number(required.has(a.tool.id)) || b.rank - a.rank)
    .map(({ tool }) => tool)
}

export function findRequestedWriteTool<T extends ToolCandidate>(tools: T[], prompt: string): T | undefined {
  const request = prompt.toLowerCase()
  if (/\b(?:without|never|don't|do not|no|only draft|instead of)\b/.test(request)) return undefined
  const destination = request.match(new RegExp(`\\b${writeAction}\\b[^.!?;\\n]{0,80}\\b(?:to|into|in|on)\\s+([a-z][a-z0-9-]{2,})`))?.[1]
  if (!destination || genericWords.has(destination)) return undefined
  const candidates = tools.filter((tool) =>
    words(tool.name).includes(destination) && new RegExp(`\\b${writeAction}(?:s|es)?\\b`, 'i').test(`${tool.name} ${tool.description ?? ''}`))
  return candidates.length === 1 ? candidates[0] : undefined
}

export function copyWorkflowSteps(source: WorkflowStep[], offset: number, includeTools: boolean): CreateWorkflowStepRequest[] {
  if (!source.length || (!includeTools && source.some((step) => step.stepType === 'Tool'))) {
    throw new Error('This source workflow is empty or contains tool steps. Select a different workflow or enable tool steps.')
  }
  const sorted = [...source].sort((a, b) => a.order - b.order)
  const orderMap = new Map(sorted.map((step, index) => [step.order, offset + index + 1]))
  function remap(order: number) {
    const newOrder = orderMap.get(order)
    if (!newOrder) throw new Error('A source workflow contains an invalid step reference.')
    return newOrder
  }

  return sorted.map(({ name, description, order, stepType, toolId, agentId, inputMappingJson, configurationJson, continueOnError }) => {
    return { name, description, order: remap(order), stepType, toolId, agentId,
      inputMappingJson: remapWorkflowInput(inputMappingJson, remap), configurationJson, continueOnError }
  })
}

export function remapWorkflowInput(inputMappingJson: string, remap: (order: number) => number) {
  const mapping = object(JSON.parse(inputMappingJson))
  if (typeof mapping.stepOrder === 'number') mapping.stepOrder = remap(mapping.stepOrder)
  if (typeof mapping.template === 'string') {
    mapping.template = mapping.template.replace(/(\{\{step)(\d+)(?=[.}])/gi, (_, start: string, number: string) => start + remap(Number(number)))
  }
  return JSON.stringify(mapping)
}
