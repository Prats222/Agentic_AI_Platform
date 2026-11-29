import assert from 'node:assert/strict'
import test from 'node:test'
import { copyWorkflowSteps, findRequestedWriteTool, parseDraft, rankWorkflowTools, remapWorkflowInput } from '../src/api/autopilot.ts'

const agent = {
  name: 'Ticket Formatter', role: 'QA Analyst', goal: 'Turn a bug report into a Jira ticket',
  instructions: 'Read the supplied report. Preserve evidence and label missing steps.',
  expectedOutput: 'JSON fields summary, stepsToReproduce, and expectedBehavior.', toolIds: [],
}
const agentOption = { id: 'agent-a', kind: 'agent', name: agent.name }
const toolOption = { id: 'tool-a', kind: 'tool', name: 'Jira uploader' }
const noWorkflow = async () => { throw new Error('Unexpected workflow lookup') }

test('agent drafts require the selected count and known tools', async () => {
  const draft = await parseDraft('agents', { agents: [agent] }, 1, [], false, noWorkflow)
  assert.deepEqual(draft.agents, [agent])
  await assert.rejects(parseDraft('agents', { agents: [agent] }, 2, [], false, noWorkflow), /exactly 2/)
  await assert.rejects(parseDraft('agents', { agents: [{ ...agent, toolIds: ['unknown'] }] }, 1, [], false, noWorkflow), /not in your catalog/)
})

test('tool drafts preserve code, dry-run sample, secrets, and actual model without including credentials', async () => {
  const code = 'import json\nprint(json.dumps({"dryRun": True}))'
  const draft = await parseDraft('tool', {
    name: 'Jira uploader', description: 'Previews the upload first.',
    pythonScript: code, requiredSecrets: ['JIRA_API_TOKEN'],
    inputSchema: { type: 'object' }, sampleInput: { dryRun: true }, generatedByModel: 'gemini-3.5-flash-lite',
  }, 1, [], false, noWorkflow)
  assert.equal(draft.tool.script, code)
  assert.deepEqual(JSON.parse(draft.tool.sample), { dryRun: true })
  assert.deepEqual(draft.tool.requiredSecrets, ['JIRA_API_TOKEN'])
  assert.equal(draft.tool.generatedByModel, 'gemini-3.5-flash-lite')
})

test('tool steps are opt-in and an agent JSON handoff is mapped explicitly', async () => {
  const raw = { name: 'Jira handoff', description: 'Format and submit a ticket', steps: [
    { kind: 'agent', id: agentOption.id }, { kind: 'tool', id: toolOption.id, input: 'agentJson' },
  ] }
  const catalog = [agentOption, toolOption]
  await assert.rejects(parseDraft('workflow', raw, 1, catalog, false, noWorkflow), /unavailable artifact/)
  const draft = await parseDraft('workflow', raw, 1, catalog, true, noWorkflow)
  assert.deepEqual(JSON.parse(draft.steps[1].inputMappingJson), { unwrapAgentJson: true })
})

test('ordinary Jira requests prioritize the actual uploader, even if it is older', () => {
  const jira = { id: 'jira', name: 'Create Jira Issue with Test Case and Script', description: 'Creates a Jira issue.' }
  const tools = [...Array.from({ length: 17 }, (_, i) => ({ id: `tool-${i}`, name: `Helper ${i}` })), jira]
  const prompt = 'Generate test cases and a test script, then upload it to Jira'
  assert.equal(findRequestedWriteTool(tools, prompt)?.id, jira.id)
  assert.equal(rankWorkflowTools(tools, prompt, [jira.id])[0].id, jira.id)
  assert.equal(findRequestedWriteTool(tools, 'Draft Jira test cases but do not upload them to Jira'), undefined)
  assert.equal(findRequestedWriteTool([...tools, { ...jira, id: 'other' }], prompt), undefined)
})

test('required tools cannot be replaced by agents and get a JSON handoff', async () => {
  const start = { name: 'Jira workflow', description: 'Prepare and submit a test case', steps: [{ kind: 'agent', id: agentOption.id }] }
  const catalog = [agentOption, toolOption]
  await assert.rejects(parseDraft('workflow', start, 1, catalog, true, noWorkflow, [toolOption.id]), /required tool exactly once/)
  const raw = { ...start, steps: [...start.steps, { kind: 'tool', id: toolOption.id, input: 'previous' }] }
  const result = await parseDraft('workflow', raw, 1, catalog, true, noWorkflow, [toolOption.id])
  assert.equal(result.steps[1].toolId, toolOption.id)
  assert.equal(result.steps[1].inputMappingJson, '{"unwrapAgentJson":true}')
  assert.equal(remapWorkflowInput(result.steps[1].inputMappingJson, () => 3), '{"unwrapAgentJson":true}')
})

test('reused workflows keep approval config and remap step references', () => {
  const config = '{"instructions":"Approve before submitting."}'
  const source = [
    { order: 3, name: 'Format', stepType: 'Agent', inputMappingJson: '{}', configurationJson: '{}', continueOnError: false },
    { order: 7, name: 'Approve', stepType: 'HumanApproval', inputMappingJson: '{"source":"step","stepOrder":3,"template":"{{step3.output}}"}', configurationJson: config, continueOnError: false },
  ]
  const copied = copyWorkflowSteps(source, 5, false)
  assert.equal(copied[1].order, 7)
  assert.equal(copied[1].configurationJson, config)
  assert.deepEqual(JSON.parse(copied[1].inputMappingJson), { source: 'step', stepOrder: 6, template: '{{step6.output}}' })
  assert.throws(() => copyWorkflowSteps([{ ...source[0], stepType: 'Tool' }], 0, false), /contains tool steps/)
})
