import AutoFixHighIcon from '@mui/icons-material/AutoFixHigh'
import SaveIcon from '@mui/icons-material/Save'
import { Alert, Autocomplete, Box, Button, Checkbox, Chip, FormControlLabel, MenuItem, Paper, Stack, TextField, ToggleButton, ToggleButtonGroup, Typography } from '@mui/material'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { findRequestedWriteTool, parseDraft, rankWorkflowTools, type CatalogItem, type Draft, type DraftKind } from '../api/autopilot'
import { apiClient, getStoredRealmId } from '../api/client'
import { getApiErrorMessage } from '../api/errorMessage'
import { SectionHeader } from '../components/SectionHeader'
import { PythonToolContract } from '../components/PythonToolContract'

export function AutopilotPage() {
  const queryClient = useQueryClient()
  const realmId = getStoredRealmId()
  return <AutopilotEditor key={realmId} invalidate={() => {
    for (const key of ['agents', 'tools', 'workflows']) void queryClient.invalidateQueries({ queryKey: [key] })
  }} />
}

function AutopilotEditor({ invalidate }: { invalidate: () => void }) {
  const [realmId] = useState(getStoredRealmId)
  const [kind, setKind] = useState<DraftKind>('agents')
  const [prompt, setPrompt] = useState('')
  const [agentCount, setAgentCount] = useState(1)
  const [includeTools, setIncludeTools] = useState(false)
  const [selectedWorkflowToolIds, setSelectedWorkflowToolIds] = useState<string[]>([])
  const [draft, setDraft] = useState<Draft>()
  const [saved, setSaved] = useState<Draft>()
  const agents = useQuery({ queryKey: ['agents'], queryFn: apiClient.getAgents, enabled: kind === 'workflow' })
  const tools = useQuery({ queryKey: ['tools'], queryFn: apiClient.getTools, enabled: kind === 'agents' || (kind === 'workflow' && includeTools) })
  const workflows = useQuery({ queryKey: ['workflows'], queryFn: apiClient.getWorkflows, enabled: kind === 'workflow' })
  const enabledTools = (tools.data?.items ?? []).filter((tool) => tool.isEnabled)
  const suggestedTool = kind === 'workflow' && includeTools && selectedWorkflowToolIds.length === 0
    ? findRequestedWriteTool(enabledTools, prompt) : undefined

  const generate = useMutation({
    mutationFn: async () => {
      const requiredToolIds = kind === 'workflow' && includeTools
        ? suggestedTool ? [suggestedTool.id] : selectedWorkflowToolIds
        : []
      if (requiredToolIds.some((id) => !enabledTools.some((tool) => tool.id === id))) {
        throw new Error('A required tool is no longer enabled or visible in this realm.')
      }
      const toolOptions = kind === 'workflow'
        ? rankWorkflowTools(enabledTools, prompt, requiredToolIds)
        : enabledTools
      const catalog: CatalogItem[] = [
        ...(kind === 'workflow' ? (agents.data?.items ?? []).filter((agent) => agent.status === 'Active').slice(0, 25).map((agent) => ({
          id: agent.id, kind: 'agent' as const, name: agent.name,
          details: [agent.role, agent.goal, agent.expectedOutput].filter(Boolean).join(' | ').slice(0, 220),
        })) : []),
        ...(kind === 'workflow' ? (workflows.data?.items ?? []).filter((workflow) =>
          workflow.steps.length > 0 && (includeTools || !workflow.steps.some((step) => step.stepType === 'Tool')))
          .slice(0, 20).map((workflow) => ({
            id: workflow.id, kind: 'workflow' as const, name: workflow.name,
            details: [workflow.description, ...[...workflow.steps].sort((a, b) => a.order - b.order).map((step) => step.name)].join(' | ').slice(0, 220),
          })) : []),
        ...((kind === 'agents' || (kind === 'workflow' && includeTools)) ? toolOptions.slice(0, 15).map((tool) => ({
          id: tool.id, name: tool.name, kind: 'tool' as const,
          details: `${tool.category}: ${tool.description ?? ''}`.slice(0, 140) + ` | Input: ${toolInputSummary(tool.inputSchemaJson)}`.slice(0, 120),
        })) : []),
      ]
      if (kind === 'workflow' && !catalog.length) throw new Error('No eligible artifacts in this realm. Create an agent or enable tool steps first.')
      const raw = await apiClient.generateAutopilotDraft({ kind, prompt: prompt.trim(), agentCount, catalog, requiredToolIds })
      if (getStoredRealmId() !== realmId) throw new Error('The realm changed. Generate a new draft in the current realm.')
      const result = await parseDraft(kind, raw, agentCount, catalog, includeTools,
        async (id) => (await apiClient.getWorkflow(id)).steps, requiredToolIds)
      if (result.kind === 'agents' && result.agents.some((agent) => agent.instructions.toLowerCase() === prompt.trim().toLowerCase())) {
        throw new Error('The model repeated the request instead of writing agent instructions. Try again with a different model.')
      }
      return result
    },
    onMutate: () => { setSaved(undefined); setDraft(undefined); save.reset() },
    onSuccess: setDraft,
  })

  const save = useMutation({
    mutationFn: async (value: Draft) => {
      if (getStoredRealmId() !== realmId) throw new Error('The realm changed. Generate a new draft in the current realm.')
      if (value.kind === 'agents') {
        await apiClient.createAgentBatch(value.agents.map((agent) => {
          const fields = [...new Set(Array.from([agent.instructions, agent.goal, agent.expectedOutput].join('\n')
            .matchAll(/\{\{\s*([a-zA-Z][a-zA-Z0-9_]*)\s*\}\}/g), (match) => match[1]))]
          return { toolIds: agent.toolIds, agent: {
            name: agent.name.trim(), description: agent.instructions.trim(), projectName: 'Autopilot', role: agent.role.trim(),
            goal: agent.goal.trim(), expectedOutput: agent.expectedOutput.trim(), tags: 'autopilot',
            modelProvider: 'Global', modelName: 'Global default', modelConfigJson: '{}', useGlobalAISettings: true,
            inputSchemaJson: JSON.stringify({ type: 'object', properties: Object.fromEntries(fields.map((name) => [name, { type: 'string' }])), required: fields }),
            status: 'Active', visibility: 'Private',
          } }
        }))
      } else if (value.kind === 'workflow') {
        await apiClient.createWorkflow({ name: value.name.trim(), description: value.description.trim(), steps: value.steps, status: 'Active', visibility: 'Private' })
      } else {
        const schema = JSON.parse(value.tool.schema)
        if (schema?.type !== 'object') throw new Error('Enter a JSON Schema with type "object".')
        await apiClient.checkAutopilotPython(value.tool.script)
        if (getStoredRealmId() !== realmId) throw new Error('The realm changed. Generate a new draft in the current realm.')
        await apiClient.createTool({
          name: value.tool.name.trim(), description: value.tool.description.trim(), category: 'PythonScript',
          endpointUrl: value.tool.script, inputSchemaJson: value.tool.schema, secretJson: '{}',
          isEnabled: true, visibility: 'Private',
        })
      }
    },
    onSuccess: (_, value) => { invalidate(); setSaved(value); setDraft(undefined) },
  })

  const busy = generate.isPending || save.isPending
  const loadingCatalog = (kind === 'workflow' && (agents.isPending || workflows.isPending))
    || ((kind === 'agents' || (kind === 'workflow' && includeTools)) && tools.isPending)
  const catalogError = (kind === 'workflow' && (agents.isError || workflows.isError))
    || ((kind === 'agents' || (kind === 'workflow' && includeTools)) && tools.isError)

  function clearDraft() {
    setDraft(undefined)
    setSaved(undefined)
    generate.reset()
    save.reset()
  }

  return (
    <Box>
      <SectionHeader eyebrow="Autopilot" title="Build with Autopilot" />
      <Stack spacing={2.5}>
        <Paper sx={{ p: { xs: 2, md: 3 } }}>
          <Stack spacing={2}>
            <ToggleButtonGroup exclusive value={kind} disabled={busy} size="small" aria-label="Artifact type"
              onChange={(_, next: DraftKind | null) => { if (next) { setKind(next); clearDraft() } }}
              sx={{ alignSelf: 'flex-start', flexWrap: 'wrap' }}>
              <ToggleButton value="agents">Agents</ToggleButton>
              <ToggleButton value="tool">Python tool</ToggleButton>
              <ToggleButton value="workflow">Workflow</ToggleButton>
            </ToggleButtonGroup>
            {kind === 'agents' && <TextField select label="Number of agents" value={agentCount} disabled={busy}
              onChange={(event) => { setAgentCount(Number(event.target.value)); clearDraft() }} sx={{ maxWidth: 200 }}>
              {[1, 2, 3].map((count) => <MenuItem key={count} value={count}>{count}</MenuItem>)}
            </TextField>}
            {kind === 'workflow' && <FormControlLabel label="Include tool steps" control={
              <Checkbox checked={includeTools} disabled={busy} onChange={(event) => { setIncludeTools(event.target.checked); clearDraft() }} />
            } />}
            {kind === 'workflow' && includeTools && (
              <Autocomplete multiple options={enabledTools}
                value={enabledTools.filter((tool) => selectedWorkflowToolIds.includes(tool.id))}
                getOptionLabel={(tool) => tool.name} isOptionEqualToValue={(a, b) => a.id === b.id}
                getOptionDisabled={(tool) => selectedWorkflowToolIds.length >= 5 && !selectedWorkflowToolIds.includes(tool.id)}
                disabled={busy} loading={tools.isPending}
                onChange={(_, selection) => { setSelectedWorkflowToolIds(selection.map((tool) => tool.id)); clearDraft() }}
                renderInput={(params) => <TextField {...params} label="Required tools" helperText={suggestedTool
                  ? `Matched from your request: ${suggestedTool.name}`
                  : 'Leave empty to let Autopilot choose matching tools.'} />} />
            )}
            <TextField label="What should it do?" value={prompt} disabled={busy} multiline minRows={4} fullWidth
              slotProps={{ htmlInput: { maxLength: 6000 } }}
              onChange={(event) => { setPrompt(event.target.value); clearDraft() }} />
            <Button variant="contained" startIcon={<AutoFixHighIcon />} sx={{ alignSelf: 'flex-start' }}
              disabled={busy || !prompt.trim() || loadingCatalog || catalogError} onClick={() => generate.mutate()}>
              {generate.isPending ? 'Generating...' : 'Generate draft'}
            </Button>
            {catalogError && <Alert severity="error">Could not load artifacts for this realm. Refresh and try again.</Alert>}
            {generate.isError && <Alert severity="error">{getApiErrorMessage(generate.error, 'Could not generate a draft.')}</Alert>}
          </Stack>
        </Paper>

        {draft && <Paper sx={{ p: { xs: 2, md: 3 } }}>
          <Stack spacing={2}>
            <Typography variant="h5">Review draft</Typography>
            {draft.kind === 'agents' && draft.agents.map((agent, index) => (
              <Stack key={index} spacing={1.5} sx={{ borderTop: 1, borderColor: 'divider', pt: 2 }}>
                <Typography variant="h6">Agent {index + 1}</Typography>
                {(['name', 'role', 'goal', 'instructions', 'expectedOutput'] as const).map((key) => (
                  <TextField key={key} label={{ name: 'Name', role: 'Role', goal: 'Goal', instructions: 'Instructions', expectedOutput: 'Expected output' }[key]}
                    value={agent[key]} disabled={busy} multiline={key === 'instructions' || key === 'expectedOutput' || key === 'goal'}
                    minRows={key === 'instructions' ? 5 : 1} fullWidth
                    onChange={(event) => setDraft({ ...draft, agents: draft.agents.map((item, i) => i === index ? { ...item, [key]: event.target.value } : item) })} />
                ))}
                <Autocomplete multiple options={enabledTools} value={enabledTools.filter((tool) => agent.toolIds.includes(tool.id))}
                  getOptionLabel={(tool) => tool.name} isOptionEqualToValue={(a, b) => a.id === b.id} disabled={busy}
                  onChange={(_, selection) => setDraft({ ...draft, agents: draft.agents.map((item, i) =>
                    i === index ? { ...item, toolIds: selection.map((tool) => tool.id) } : item) })}
                  renderInput={(params) => <TextField {...params} label="Optional tools" />} />
              </Stack>
            ))}
            {draft.kind === 'tool' && <>
              {draft.tool.generatedByModel && <Typography variant="caption" color="text.secondary">
                Drafted with {draft.tool.generatedByModel}
              </Typography>}
              <PythonToolContract secretName={draft.tool.requiredSecrets[0]} />
              {(['name', 'description', 'script', 'schema'] as const).map((key) => (
                <TextField key={key} label={{ name: 'Name', description: 'Description', script: 'Python script', schema: 'Input schema' }[key]}
                  value={draft.tool[key]} disabled={busy} multiline={key !== 'name'} minRows={key === 'script' ? 8 : 1}
                  maxRows={key === 'script' ? 20 : 12}
                  onChange={(event) => setDraft({ ...draft, tool: { ...draft.tool, [key]: event.target.value } })} />
              ))}
              <Alert severity="info">Review the code before saving. Autopilot does not run it against external services.</Alert>
              {draft.tool.requiredSecrets.length > 0 && <Alert severity="warning">After saving, add these keys in Toolbox &gt; Edit &gt; Secrets JSON: {draft.tool.requiredSecrets.join(', ')}. Do not paste tokens into Autopilot.</Alert>}
              <TextField label="Sample input" value={draft.tool.sample} multiline maxRows={8} slotProps={{ input: { readOnly: true } }} />
            </>}
            {draft.kind === 'workflow' && <>
              <TextField label="Name" value={draft.name} disabled={busy} onChange={(event) => setDraft({ ...draft, name: event.target.value })} />
              <TextField label="Description" value={draft.description} disabled={busy} multiline
                onChange={(event) => setDraft({ ...draft, description: event.target.value })} />
              <Stack sx={{ gap: 1, flexWrap: 'wrap' }} direction="row">
                {draft.steps.map((step) => <Chip key={step.order} variant="outlined"
                  color={step.stepType === 'Tool' ? 'secondary' : 'default'}
                  label={`${step.order}. ${step.stepType}: ${step.name}`}
                  sx={{ maxWidth: '100%', height: 'auto', '& .MuiChip-label': { whiteSpace: 'normal', py: 0.5 } }} />)}
              </Stack>
            </>}
            <Button variant="contained" startIcon={<SaveIcon />} sx={{ alignSelf: 'flex-start' }}
              disabled={busy || (draft.kind === 'agents' && draft.agents.some((agent) =>
                ![agent.name, agent.role, agent.goal, agent.instructions, agent.expectedOutput].every((value) => value.trim())))}
              onClick={() => save.mutate(draft)}>
              {save.isPending ? 'Saving...' : 'Save privately'}
            </Button>
            {save.isError && <Alert severity="error">{getApiErrorMessage(save.error, 'Could not save the draft.')}</Alert>}
          </Stack>
        </Paper>}
        {saved && <Alert severity="success" action={
          <Button component={Link} to={saved.kind === 'tool' ? '/tools' : saved.kind === 'agents' ? '/agents' : '/workflows'} color="inherit">Open</Button>
        }>
          {saved.kind === 'agents' ? `Saved ${saved.agents.length} private agent(s).` : 'Saved privately.'}
          {saved.kind === 'tool' && saved.tool.requiredSecrets.length > 0
            && ` Add ${saved.tool.requiredSecrets.join(', ')} in the tool's Secrets JSON before running it.`}
        </Alert>}
      </Stack>
    </Box>
  )
}

function toolInputSummary(value: string) {
  try {
    const { properties, required } = JSON.parse(value)
    const fields = Object.keys(properties ?? {}).filter((key) => key !== 'secrets')
    return fields.map((key) => `${key}${Array.isArray(required) && required.includes(key) ? ' (required)' : ''}`).join(', ') || 'JSON object'
  } catch {
    return 'JSON object'
  }
}
