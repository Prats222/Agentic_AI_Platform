import { Alert, Box, Button, IconButton, InputAdornment, Paper, Stack, Tab, Tabs, TextField, Tooltip, Typography } from '@mui/material'
import LoginIcon from '@mui/icons-material/Login'
import RocketLaunchIcon from '@mui/icons-material/RocketLaunch'
import GitHubIcon from '@mui/icons-material/GitHub'
import LanguageIcon from '@mui/icons-material/Language'
import LinkedInIcon from '@mui/icons-material/LinkedIn'
import VisibilityIcon from '@mui/icons-material/Visibility'
import VisibilityOffIcon from '@mui/icons-material/VisibilityOff'
import { useState } from 'react'
import type { FormEvent } from 'react'
import { Navigate } from 'react-router-dom'
import axios from 'axios'
import { Logo } from '../components/Logo'
import { LoginShowcase } from '../components/LoginShowcase'
import { apiClient } from '../api/client'
import { useAuth } from '../state/AuthContext'

export function LoginPage() {
  const { login, signUp, isAuthenticated } = useAuth()
  const [mode, setMode] = useState<'signin' | 'signup'>('signin')
  const [displayName, setDisplayName] = useState('Platform Builder')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [passwordVisible, setPasswordVisible] = useState(false)
  const [error, setError] = useState('')
  const [success, setSuccess] = useState('')
  const [loading, setLoading] = useState(false)
  const [resending, setResending] = useState(false)

  function changeMode(nextMode: typeof mode) {
    setMode(nextMode)
    setError('')
    setSuccess('')
    setEmail('')
    setPassword('')
    setPasswordVisible(false)
    if (nextMode === 'signup') setDisplayName('Platform Builder')
  }

  if (isAuthenticated) {
    return <Navigate to="/" replace />
  }

  async function handleSubmit(event: FormEvent) {
    event.preventDefault()
    setLoading(true)
    setError('')
    setSuccess('')
    try {
      await login(email, password)
    } catch (loginError) {
      setError(getAuthErrorMessage(loginError, 'Login failed. Check that the API is running and the credentials are correct.'))
    } finally {
      setLoading(false)
    }
  }

  async function handleSignUp(event: FormEvent) {
    event.preventDefault()
    setLoading(true)
    setError('')
    setSuccess('')
    try {
      const result = await signUp(displayName, email, password)
      setMode('signin')
      setPassword('')
      setPasswordVisible(false)
      setSuccess(
        result.confirmationEmailSent
          ? `Account created. You can sign in now. We also sent an optional verification link to ${result.email}.`
          : `Account created for ${result.email}. You can sign in now; email verification is temporarily unavailable.`,
      )
    } catch (signUpError) {
      setError(getAuthErrorMessage(signUpError, 'Registration failed. Use a valid email and a strong password. Password must be at least 8 characters and include uppercase, lowercase, number, and special character.'))
    } finally {
      setLoading(false)
    }
  }

  async function handleResendConfirmation() {
    if (!email.trim()) {
      setError('Enter your email address first.')
      return
    }

    setResending(true)
    setError('')
    setSuccess('')
    try {
      await apiClient.resendConfirmation(email)
      setSuccess('If that account exists and is not verified, a fresh verification link has been sent.')
    } catch (resendError) {
      setError(getAuthErrorMessage(resendError, 'Could not resend the confirmation email. Please try again shortly.'))
    } finally {
      setResending(false)
    }
  }

  return (
    <Box
      sx={{
        minHeight: '100vh',
        display: 'grid',
        placeItems: 'center',
        p: { xs: 1.5, md: 3 },
      }}
    >
      <Paper
        sx={{
          width: 'min(1500px, 100%)',
          minHeight: { xs: 'auto', md: 'calc(100vh - 48px)' },
          display: 'grid',
          gridTemplateColumns: { xs: '1fr', md: '1.12fr 0.88fr' },
          gridTemplateAreas: { xs: '"form" "preview"', md: '"preview form"' },
          overflow: 'hidden',
          background: 'linear-gradient(145deg, rgba(13,22,36,0.98), rgba(7,11,18,0.96))',
        }}
      >
        <Box
          component="form"
          onSubmit={mode === 'signup' ? handleSignUp : handleSubmit}
          sx={{
            gridArea: 'form',
            minWidth: 0,
            p: { xs: 2.5, md: 4, lg: 5 },
            bgcolor: 'rgba(255,255,255,0.035)',
            borderLeft: { md: '1px solid' },
            borderColor: 'divider',
            display: 'flex',
            flexDirection: 'column',
            justifyContent: 'center',
            gap: 2.2,
          }}
        >
          <Box sx={{ display: { md: 'none' }, mb: 1 }}><Logo /></Box>
          <Typography variant="h5">{mode === 'signup' ? 'Create account' : 'Sign in'}</Typography>
          <Tabs
            value={mode}
            onChange={(_, value) => changeMode(value)}
            variant="fullWidth"
            sx={{ minHeight: 42, '& .MuiTab-root': { minWidth: 0, px: 0.5 } }}
          >
            <Tab value="signin" label="Sign in" />
            <Tab value="signup" label="Register" />
          </Tabs>
          {mode === 'signup' && (
            <TextField
              label="Display Name"
              value={displayName}
              onChange={(event) => setDisplayName(event.target.value)}
              fullWidth
            />
          )}
          <TextField label="Email" autoComplete="username" value={email} onChange={(event) => setEmail(event.target.value)} fullWidth />
          <TextField
            label="Password"
            type={passwordVisible ? 'text' : 'password'}
            autoComplete={mode === 'signup' ? 'new-password' : 'current-password'}
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            slotProps={{
              input: {
                endAdornment: (
                  <InputAdornment position="end">
                    <Tooltip title={passwordVisible ? 'Hide password' : 'Show password'}>
                      <IconButton
                        type="button"
                        edge="end"
                        aria-label={passwordVisible ? 'Hide password' : 'Show password'}
                        onMouseDown={(event) => event.preventDefault()}
                        onClick={() => setPasswordVisible((visible) => !visible)}
                      >
                        {passwordVisible ? <VisibilityOffIcon /> : <VisibilityIcon />}
                      </IconButton>
                    </Tooltip>
                  </InputAdornment>
                ),
              },
            }}
            fullWidth
          />
          {error && <Alert severity="error">{error}</Alert>}
          {success && <Alert severity="success">{success}</Alert>}
          <Button type="submit" size="large" variant="contained" startIcon={<LoginIcon />} disabled={loading}>
            {loading ? 'Working...' : mode === 'signup' ? 'Create account' : 'Enter PratsPilot'}
          </Button>
          {mode === 'signin' && (
            <Button
              type="button"
              variant="text"
              onClick={handleResendConfirmation}
              disabled={resending}
            >
              {resending ? 'Sending...' : 'Resend verification email'}
            </Button>
          )}
          <Alert severity="warning" variant="outlined">
            Free hosting may take about 30 seconds to wake after inactivity. If the first sign-in attempt fails, wait briefly and try again.
          </Alert>
          {mode === 'signup' && (
            <Typography variant="caption" color="text.secondary">
              Use a valid email. Password needs 8+ characters with uppercase, lowercase, number, and special character.
            </Typography>
          )}
        </Box>
        <Box sx={{ gridArea: 'preview', p: { xs: 2.5, md: 4 }, display: 'flex', flexDirection: 'column', minWidth: 0 }}>
          <Box sx={{ display: { xs: 'none', md: 'block' }, mb: 3 }}><Logo /></Box>
          <Box sx={{ my: { md: 'auto' } }}><LoginShowcase /></Box>
          <Stack
            direction="row"
            sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 1.5, color: 'secondary.main', pt: 3 }}
          >
            <Stack direction="row" spacing={1.2} sx={{ alignItems: 'center' }}>
              <RocketLaunchIcon />
              <Typography variant="body2" sx={{ fontWeight: 800 }}>
                Connected to ASP.NET Core + SQL Server
              </Typography>
            </Stack>
            <Stack direction="row" spacing={0.5} aria-label="Prateek Mishra links">
              <Tooltip title="LinkedIn">
                <IconButton
                  component="a"
                  href="https://www.linkedin.com/in/prateek-mishra-686945243/"
                  target="_blank"
                  rel="noopener noreferrer"
                  aria-label="Open Prateek Mishra's LinkedIn profile"
                  color="inherit"
                >
                  <LinkedInIcon />
                </IconButton>
              </Tooltip>
              <Tooltip title="GitHub">
                <IconButton
                  component="a"
                  href="https://github.com/Prats222"
                  target="_blank"
                  rel="noopener noreferrer"
                  aria-label="Open Prateek Mishra's GitHub profile"
                  color="inherit"
                >
                  <GitHubIcon />
                </IconButton>
              </Tooltip>
              <Tooltip title="Portfolio">
                <IconButton
                  component="a"
                  href="https://portfolio-prateek.vercel.app/"
                  target="_blank"
                  rel="noopener noreferrer"
                  aria-label="Open Prateek Mishra's portfolio"
                  color="inherit"
                >
                  <LanguageIcon />
                </IconButton>
              </Tooltip>
            </Stack>
          </Stack>
        </Box>
      </Paper>
    </Box>
  )
}

function getAuthErrorMessage(error: unknown, fallback: string) {
  if (!axios.isAxiosError(error)) {
    return fallback
  }

  const data = error.response?.data as {
    message?: string
    title?: string
    detail?: string
    errors?: Record<string, string[]> | string[]
  } | undefined

  if (Array.isArray(data?.errors) && data.errors.length) {
    return data.errors.join(' ')
  }

  if (data?.errors && !Array.isArray(data.errors)) {
    return Object.values(data.errors).flat().join(' ')
  }

  return data?.detail ?? data?.message ?? data?.title ?? fallback
}
