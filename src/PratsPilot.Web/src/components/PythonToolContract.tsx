import { Box, Stack, Typography } from '@mui/material'

export function PythonToolContract({ secretName = 'API_TOKEN' }: { secretName?: string }) {
  const key = JSON.stringify(secretName)
  return (
    <Box sx={{ border: 1, borderColor: 'divider', borderRadius: 2, p: 1.5, minWidth: 0, bgcolor: 'action.hover' }}>
      <Stack spacing={0.75}>
        <Typography variant="subtitle2">Python input and secrets</Typography>
        <Typography variant="body2" color="text.secondary">
          Read input from stdin and print one JSON result. Put tokens in <strong>Secrets JSON</strong>.
          The runtime injects them under <code>data["secrets"]</code>, not as environment variables.
          Don&apos;t use <code>os.getenv()</code>, a <code>.env</code> file, or hard-coded tokens. Never print secrets.
        </Typography>
        <Box component="pre" sx={{ m: 0, overflowX: 'auto', fontSize: 13 }}>{`import json
import sys

data = json.load(sys.stdin)
token = data.get("secrets", {}).get(${key})
print(json.dumps({"configured": bool(token)}))`}</Box>
        <Typography variant="caption" color="text.secondary">
          Secrets JSON example: <code>{JSON.stringify({ [secretName]: 'your-token' })}</code>
        </Typography>
      </Stack>
    </Box>
  )
}
