import { Alert, Box, Button, Chip, Grid, Paper, Stack, TextField, Typography } from '@mui/material'
import DeleteIcon from '@mui/icons-material/Delete'
import EditIcon from '@mui/icons-material/Edit'
import SaveIcon from '@mui/icons-material/Save'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useMemo, useRef, useState } from 'react'
import type { DragEvent } from 'react'
import { apiClient } from '../api/client'
import { remapWorkflowInput } from '../api/autopilot'
import { getApiErrorMessage } from '../api/errorMessage'
import type { Workflow, WorkflowStep } from '../api/types'
import { DataPanel } from '../components/DataPanel'
import { AdminVerifiedChip } from '../components/AdminVerifiedChip'
import { ArtifactVisibilityChip, ArtifactVisibilityField } from '../components/ArtifactVisibilityField'
import { PublishArtifactButton } from '../components/PublishArtifactButton'
import { SectionHeader } from '../components/SectionHeader'
import { useAuth } from '../state/AuthContext'

type BuilderStep = {
  id: string
  existingStep?: WorkflowStep
  type: 'Agent' | 'Tool' | 'HumanApproval'
  name: string
}

export function WorkflowsPage() {
  const queryClient = useQueryClient()
  const { user } = useAuth()
  const workflows = useQuery({ queryKey: ['workflows'], queryFn: apiClient.getWorkflows })
  const agents = useQuery({ queryKey: ['agents'], queryFn: apiClient.getAgents })
  const tools = useQuery({ queryKey: ['tools'], queryFn: apiClient.getTools })
  const [workflowName, setWorkflowName] = useState('')
  const [workflowDescription, setWorkflowDescription] = useState('')
  const [workflowVisibility, setWorkflowVisibility] = useState<'Private' | 'Realm'>('Private')
  const [editingWorkflowId, setEditingWorkflowId] = useState<string | undefined>()
  const [search, setSearch] = useState('')
  const [steps, setSteps] = useState<BuilderStep[]>([])
  const formRef = useRef<HTMLDivElement | null>(null)
  const canModify = (workflow: Workflow) => Boolean(user?.roles.includes('Admin') || !workflow.createdByUserId || workflow.createdByUserId === user?.userId)

  const searchableAgents = useMemo(() => {
    const value = search.trim().toLowerCase()
    const filtered = (agents.data?.items ?? [])
      .filter((agent) => workflowVisibility === 'Private' || agent.visibility === 'Realm')
      .filter((agent) => [agent.name, agent.projectName, agent.role, agent.tags].some((field) => field?.toLowerCase().includes(value)))
    return value ? filtered : latestItems(filtered, 4)
  }, [agents.data, search, workflowVisibility])

  const searchableTools = useMemo(() => {
    const value = search.trim().toLowerCase()
    const filtered = (tools.data?.items ?? [])
      .filter((tool) => workflowVisibility === 'Private' || tool.visibility === 'Realm')
      .filter((tool) => [tool.name, tool.category].some((field) => field?.toLowerCase().includes(value)))
    return value ? filtered : latestItems(filtered, 4)
  }, [tools.data, search, workflowVisibility])

  const createWorkflow = useMutation({
    mutationFn: async () => {
      const workflow = await apiClient.createWorkflow({
        name: workflowName,
        description: workflowDescription,
        status: 'Active',
        visibility: workflowVisibility,
      })

      for (const [index, step] of steps.entries()) {
        await apiClient.createWorkflowStep(workflow.id, {
          name: step.name,
          order: index + 1,
          stepType: step.type,
          agentId: step.type === 'Agent' ? step.id : undefined,
          toolId: step.type === 'Tool' ? step.id : undefined,
          inputMappingJson: index === 0 ? '{"source":"original"}' : '{}',
          configurationJson: step.type === 'HumanApproval'
            ? '{"instructions":"Review this output before the workflow continues."}'
            : '{}',
          continueOnError: false,
        })
      }

      return workflow
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['workflows'] })
      resetWorkflowForm()
    },
  })

  const updateWorkflow = useMutation({
    mutationFn: async () => {
      const workflowId = editingWorkflowId!
      const existingWorkflow = await apiClient.getWorkflow(workflowId)
      const request = {
        name: workflowName,
        description: workflowDescription,
        status: 'Active',
        visibility: workflowVisibility,
      } as const

      const originalIds = [...existingWorkflow.steps].sort((a, b) => a.order - b.order).map((step) => step.id)
      if (steps.length === originalIds.length && steps.every((step, index) => step.existingStep?.id === originalIds[index])) {
        return apiClient.updateWorkflow(workflowId, request)
      }

      const newOrders = new Map(steps.flatMap((step, index) =>
        step.existingStep ? [[step.existingStep.order, index + 1] as const] : []))
      const nextSteps = steps.map((step, index) => {
        const next = buildWorkflowStepRequest(step, index)
        if (step.existingStep) {
          next.inputMappingJson = remapWorkflowInput(step.existingStep.inputMappingJson, (order) => {
            const newOrder = newOrders.get(order)
            if (!newOrder) throw new Error(`"${step.name}" still depends on step ${order}. Keep that step or remove the dependent step first.`)
            return newOrder
          })
          if (JSON.parse(next.inputMappingJson).unwrapAgentJson === true && steps[index - 1]?.type !== 'Agent') {
            throw new Error(`"${step.name}" needs an agent immediately before it to prepare its input.`)
          }
        }
        return next
      })

      if (workflowVisibility === 'Private') {
        await apiClient.updateWorkflow(workflowId, request)
      }

      for (const step of existingWorkflow.steps ?? []) {
        await apiClient.deleteWorkflowStep(workflowId, step.id)
      }

      for (const step of nextSteps) {
        await apiClient.createWorkflowStep(workflowId, step)
      }

      if (workflowVisibility === 'Realm') {
        await apiClient.updateWorkflow(workflowId, request)
      }

      return apiClient.getWorkflow(workflowId)
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['workflows'] })
      resetWorkflowForm()
    },
  })

  const deleteWorkflow = useMutation({
    mutationFn: (id: string) => apiClient.deleteWorkflow(id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['workflows'] })
    },
  })

  function dragStart(event: DragEvent, step: BuilderStep) {
    event.dataTransfer.setData('application/json', JSON.stringify(step))
  }

  function dropStep(event: DragEvent) {
    event.preventDefault()
    const raw = event.dataTransfer.getData('application/json')
    if (!raw) return
    const step = JSON.parse(raw) as BuilderStep
    setSteps((current) => [...current, step])
  }

  function resetWorkflowForm() {
    setWorkflowName('')
    setWorkflowDescription('')
    setWorkflowVisibility('Private')
    setEditingWorkflowId(undefined)
    setSteps([])
  }

  function editWorkflow(workflow: Workflow) {
    setEditingWorkflowId(workflow.id)
    setWorkflowName(workflow.name)
    setWorkflowDescription(workflow.description ?? '')
    setWorkflowVisibility(workflow.visibility)
    setSteps([...(workflow.steps ?? [])].sort((left, right) => left.order - right.order).map((step) => {
      const agent = (agents.data?.items ?? []).find((item) => item.id === step.agentId)
      const tool = (tools.data?.items ?? []).find((item) => item.id === step.toolId)
      return {
        id: step.stepType === 'Agent' ? step.agentId ?? step.id : step.stepType === 'Tool' ? step.toolId ?? step.id : 'human-approval',
        existingStep: step,
        type: step.stepType as BuilderStep['type'],
        name: agent?.name ?? tool?.name ?? step.name,
      }
    }))
    window.setTimeout(() => formRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 0)
  }

  return (
    <Box>
      <SectionHeader eyebrow="Workflow Builder" title={editingWorkflowId ? 'Edit workflow details' : 'Search agents, drag steps, create orchestration'} />
      <Grid container spacing={2.5} sx={{ mb: 2.5 }}>
        <Grid size={{ xs: 12, lg: 5 }}>
          <Paper ref={formRef} sx={{ p: 3 }}>
            <Typography variant="h5">Agent and Tool Search</Typography>
            <TextField label="Search by project, role, tag, category" value={search} onChange={(e) => setSearch(e.target.value)} fullWidth sx={{ my: 2 }} />
            {!search.trim() && (
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mb: 1 }}>
                Showing latest 4 agents and latest 4 tools. Search to browse everything.
              </Typography>
            )}
            <Stack spacing={1.2}>
              <StepCard id="human-approval" type="HumanApproval" name="Human Approval Gate" meta="Pause workflow for review" onDragStart={dragStart} />
              {searchableAgents.map((agent) => (
                <StepCard key={agent.id} id={agent.id} type="Agent" name={agent.name} meta={agent.projectName || agent.role || 'Agent'} onDragStart={dragStart} />
              ))}
              {searchableTools.map((tool) => (
                <StepCard key={tool.id} id={tool.id} type="Tool" name={tool.name} meta={tool.category} onDragStart={dragStart} />
              ))}
            </Stack>
          </Paper>
        </Grid>
        <Grid size={{ xs: 12, lg: 7 }}>
          <Paper sx={{ p: 3 }}>
            <Typography variant="h5">{editingWorkflowId ? 'Workflow Details' : 'Workflow Canvas'}</Typography>
            <Grid container spacing={2} sx={{ mt: 0.5 }}>
              <Grid size={{ xs: 12, md: 6 }}>
                <TextField label="Workflow Name" value={workflowName} onChange={(e) => setWorkflowName(e.target.value)} fullWidth />
              </Grid>
              <Grid size={{ xs: 12, md: 6 }}>
                <TextField
                  label="Description"
                  value={workflowDescription}
                  onChange={(e) => setWorkflowDescription(e.target.value)}
                  multiline
                  minRows={4}
                  fullWidth
                  sx={resizableTextAreaSx}
                />
              </Grid>
            </Grid>
            <Box sx={{ mt: 2, maxWidth: 420 }}>
              <ArtifactVisibilityField value={workflowVisibility} onChange={setWorkflowVisibility} />
            </Box>
            <Box
              onDragOver={(event) => event.preventDefault()}
              onDrop={dropStep}
              sx={{
                mt: 2,
                minHeight: 220,
                border: '1px dashed',
                borderColor: 'primary.main',
                borderRadius: 2,
                p: 2,
                bgcolor: 'rgba(54,211,201,0.05)',
              }}
            >
              {steps.length === 0 ? (
                <Typography color="text.secondary">Drag agents or tools here to build the workflow path.</Typography>
              ) : (
                <Stack spacing={1.2}>
                  {steps.map((step, index) => (
                    <Box key={`${step.type}-${step.id}-${index}`} sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
                      <Chip color={step.type === 'Agent' ? 'primary' : step.type === 'Tool' ? 'secondary' : 'warning'} label={`${index + 1}. ${step.type}`} />
                      <Typography sx={{ flex: 1, fontWeight: 800 }}>{step.name}</Typography>
                      <Button size="small" onClick={() => setSteps((current) => current.filter((_, itemIndex) => itemIndex !== index))}>
                        Remove
                      </Button>
                    </Box>
                  ))}
                </Stack>
              )}
            </Box>
            <Button
              sx={{ mt: 2 }}
              variant="contained"
              startIcon={<SaveIcon />}
              onClick={() => (editingWorkflowId ? updateWorkflow.mutate() : createWorkflow.mutate())}
              disabled={!workflowName || steps.length === 0 || createWorkflow.isPending || updateWorkflow.isPending}
            >
              {editingWorkflowId ? 'Save Workflow' : 'Create Workflow'}
            </Button>
            {editingWorkflowId && (
              <Button sx={{ mt: 2, ml: 1 }} variant="outlined" onClick={resetWorkflowForm}>
                Cancel
              </Button>
            )}
            {(createWorkflow.isError || updateWorkflow.isError || deleteWorkflow.isError) && (
              <Alert severity="error" sx={{ mt: 2 }}>
                {getApiErrorMessage(createWorkflow.error ?? updateWorkflow.error ?? deleteWorkflow.error, 'Workflow action failed.')}
              </Alert>
            )}
          </Paper>
        </Grid>
      </Grid>
      <DataPanel<Workflow>
        title="Workflows"
        subtitle="Each workflow can chain tool and agent steps with mapped step inputs."
        rows={workflows.data?.items ?? []}
        loading={workflows.isLoading}
        columns={[
          {
            key: 'name',
            label: 'Workflow',
            render: (row) => (
              <Box>
                <Stack direction="row" sx={{ gap: 1, flexWrap: 'wrap', alignItems: 'center' }}>
                  <Typography sx={{ fontWeight: 900 }}>{row.name}</Typography>
                  <AdminVerifiedChip publishedAt={row.publishedAt} publishedByDisplayName={row.publishedByDisplayName} />
                  <ArtifactVisibilityChip visibility={row.visibility} />
                </Stack>
                <Typography variant="caption" color="text.secondary">
                  {row.description || 'No description'}
                </Typography>
              </Box>
            ),
          },
          { key: 'status', label: 'Status', render: (row) => <Chip size="small" color="success" label={row.status} /> },
          {
            key: 'steps',
            label: 'Steps',
            render: (row) => (
              <Stack direction="row" sx={{ gap: 1, flexWrap: 'wrap' }}>
                {(row.steps ?? []).length ? row.steps.map((step) => <Chip key={step.id} size="small" label={`${step.order}. ${step.stepType}`} />) : <Chip size="small" label="Open details to view" />}
              </Stack>
            ),
          },
          { key: 'id', label: 'ID', render: (row) => <Typography variant="caption">{row.id}</Typography> },
          { key: 'owner', label: 'Owner', render: (row) => row.createdByDisplayName || 'system' },
          {
            key: 'actions',
            label: 'Actions',
            render: (row) => (
              <Stack direction="row" sx={{ gap: 1, flexWrap: 'wrap' }}>
                <PublishArtifactButton artifactType="workflow" artifactId={row.id} artifactName={row.name} realmId={row.realmId} />
                {canModify(row) ? (
                  <>
                    <Button size="small" variant="outlined" startIcon={<EditIcon />} onClick={() => editWorkflow(row)}>
                      Edit
                    </Button>
                    <Button
                      size="small"
                      color="error"
                      variant="outlined"
                      startIcon={<DeleteIcon />}
                      onClick={() => window.confirm(`Delete workflow "${row.name}"?`) && deleteWorkflow.mutate(row.id)}
                    >
                      Delete
                    </Button>
                  </>
                ) : (
                  <Chip size="small" label="View only" />
                )}
              </Stack>
            ),
          },
        ]}
      />
    </Box>
  )
}

function buildWorkflowStepRequest(step: BuilderStep, index: number) {
  return {
    name: step.name,
    description: step.existingStep?.description,
    order: index + 1,
    stepType: step.type,
    agentId: step.type === 'Agent' ? step.id : undefined,
    toolId: step.type === 'Tool' ? step.id : undefined,
    inputMappingJson: index === 0 ? '{"source":"original"}' : '{}',
    configurationJson: step.existingStep?.configurationJson ?? (step.type === 'HumanApproval'
      ? '{"instructions":"Review this output before the workflow continues."}'
      : '{}'),
    continueOnError: step.existingStep?.continueOnError ?? false,
  }
}

function latestItems<T extends { createdAt: string }>(items: T[], count: number) {
  return [...items]
    .sort((left, right) => new Date(right.createdAt).getTime() - new Date(left.createdAt).getTime())
    .slice(0, count)
}

const resizableTextAreaSx = {
  '& textarea': {
    resize: 'vertical',
  },
}

function StepCard({
  id,
  type,
  name,
  meta,
  onDragStart,
}: {
  id: string
  type: 'Agent' | 'Tool' | 'HumanApproval'
  name: string
  meta: string
  onDragStart: (event: DragEvent, step: BuilderStep) => void
}) {
  return (
    <Box
      draggable
      onDragStart={(event) => onDragStart(event, { id, type, name })}
      sx={{
        border: '1px solid',
        borderColor: 'divider',
        borderRadius: 2,
        p: 1.5,
        cursor: 'grab',
        bgcolor: 'rgba(255,255,255,0.035)',
      }}
    >
      <Stack direction="row" sx={{ gap: 1, alignItems: 'center' }}>
        <Chip size="small" label={type} color={type === 'Agent' ? 'primary' : type === 'Tool' ? 'secondary' : 'warning'} />
        <Box>
          <Typography sx={{ fontWeight: 900 }}>{name}</Typography>
          <Typography variant="caption" color="text.secondary">
            {meta}
          </Typography>
        </Box>
      </Stack>
    </Box>
  )
}
