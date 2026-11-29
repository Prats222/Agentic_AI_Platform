import ArrowForwardIcon from '@mui/icons-material/ArrowForward'
import ChevronLeftIcon from '@mui/icons-material/ChevronLeft'
import ChevronRightIcon from '@mui/icons-material/ChevronRight'
import PauseIcon from '@mui/icons-material/Pause'
import PlayArrowIcon from '@mui/icons-material/PlayArrow'
import { Box, Button, Dialog, IconButton, Stack, Tooltip, Typography, useMediaQuery } from '@mui/material'
import { useEffect, useRef, useState } from 'react'

const films = [
  {
    name: 'Autopilot',
    caption: 'From a brief to agents, tools, and workflows.',
    description: 'PratsPilot Autopilot: draft agents from a brief, review their instructions, and assemble a workflow with a Jira tool step.',
    video: '/media/autopilot-film.mp4',
    poster: '/media/autopilot-film.jpg',
  },
  {
    name: 'Battle Arena',
    caption: 'Two agents. One challenge. One winner.',
    description: 'PratsPilot Battle Arena: two agents solve the same bug-fix challenge and an AI judge scores their submissions.',
    video: '/media/arena-preview.mp4',
    poster: '/media/arena-preview.jpg',
  },
] as const

const intro = films[0]
const introKey = 'pratspilot.loginIntro.v1'
const introDurationMs = 3400
let introSeen = false

function LoginIntro({ open, onClose }: { open: boolean; onClose: () => void }) {
  return (
    <Dialog
      fullScreen
      open={open}
      onClose={onClose}
      transitionDuration={{ enter: 0, exit: 280 }}
      slotProps={{
        paper: {
          'aria-label': 'PratsPilot opening film',
          sx: {
            position: 'relative',
            display: 'grid',
            placeItems: 'center',
            bgcolor: '#090d13',
            backgroundImage: 'none',
            overflow: 'hidden',
          },
        },
      }}
    >
      <Box
        component="video"
        src={intro.video}
        poster="/media/autopilot-intro.jpg"
        autoPlay
        muted
        playsInline
        disablePictureInPicture
        aria-hidden
        onError={onClose}
        sx={{
          position: 'absolute', top: 0, left: '50%', transform: 'translateX(-50%)',
          width: { xs: '150%', sm: '100%' }, height: '100%', objectFit: 'contain',
        }}
      />
      <Button
        autoFocus
        onClick={onClose}
        endIcon={<ArrowForwardIcon />}
        sx={{
          position: 'absolute',
          top: 'max(16px, env(safe-area-inset-top))',
          right: 'max(16px, env(safe-area-inset-right))',
          color: '#f1f5f9',
          bgcolor: 'rgba(9,13,19,0.84)',
          border: '1px solid #596878',
          '&:hover': { bgcolor: '#222c37' },
        }}
      >
        Skip intro
      </Button>
    </Dialog>
  )
}

export function LoginShowcase() {
  const reducedMotion = useMediaQuery('(prefers-reduced-motion: reduce)', { noSsr: true })
  const [introOpen, setIntroOpen] = useState(() => {
    if (introSeen || window.matchMedia('(prefers-reduced-motion: reduce)').matches) return false
    try {
      return sessionStorage.getItem(introKey) !== 'seen'
    } catch {
      return true
    }
  })
  const [index, setIndex] = useState(0)
  const [mediaFailed, setMediaFailed] = useState(false)
  const [playPreference, setPlayPreference] = useState<boolean>()
  const playing = playPreference ?? !reducedMotion
  const video = useRef<HTMLVideoElement>(null)
  const film = films[index]

  useEffect(() => {
    if (!introOpen) return
    if (reducedMotion) {
      setIntroOpen(false)
      return
    }
    introSeen = true
    try {
      sessionStorage.setItem(introKey, 'seen')
    } catch {
      // Keep the in-memory flag when browser storage is unavailable.
    }
    const timer = window.setTimeout(() => {
      if (video.current && video.current.readyState > 0) video.current.currentTime = introDurationMs / 1000
      setIntroOpen(false)
    }, introDurationMs)
    return () => window.clearTimeout(timer)
  }, [introOpen, reducedMotion])

  function selectFilm(nextIndex: number) {
    if (nextIndex === index) return
    setMediaFailed(false)
    setIndex(nextIndex)
  }

  useEffect(() => {
    const activeVideo = video.current
    if (!activeVideo || mediaFailed) return
    if (playing && !introOpen) {
      let current = true
      void activeVideo.play().catch(() => { if (current) setPlayPreference(false) })
      return () => { current = false }
    }
    activeVideo.pause()
  }, [index, playing, mediaFailed, introOpen])

  useEffect(() => {
    if (!playing || !mediaFailed) return
    const timer = window.setTimeout(() => {
      setMediaFailed(false)
      setIndex((value) => (value + 1) % films.length)
    }, 6000)
    return () => window.clearTimeout(timer)
  }, [mediaFailed, playing])

  const playLabel = playing ? 'Pause previews' : 'Play previews'
  const nextIndex = (index + 1) % films.length
  const previousIndex = (index - 1 + films.length) % films.length

  return (
    <Box component="section" aria-label="PratsPilot product films" sx={{ minWidth: 0 }}>
      <LoginIntro open={introOpen && !reducedMotion} onClose={() => setIntroOpen(false)} />
      <Box
        sx={{
          aspectRatio: '16 / 9',
          overflow: 'hidden',
          border: '1px solid #303c4d',
          borderRadius: 2,
          bgcolor: '#090d13',
        }}
      >
        <Box
          component="video"
          key={film.video}
          ref={video}
          src={film.video}
          poster={film.poster}
          aria-label={film.description}
          muted
          playsInline
          preload={playing ? 'metadata' : 'none'}
          disablePictureInPicture
          onError={() => setMediaFailed(true)}
          onEnded={() => { if (playing) selectFilm(nextIndex) }}
          sx={{
            width: '100%', height: '100%', display: 'block', objectFit: 'contain',
            animation: reducedMotion ? 'none' : 'film-in 240ms ease-out',
            '@keyframes film-in': { from: { opacity: 0.4 }, to: { opacity: 1 } },
          }}
        />
      </Box>
      <Stack
        direction="row"
        sx={{
          alignItems: 'center', justifyContent: 'space-between', gap: 1, mt: 1.25,
          flexWrap: { xs: 'wrap', sm: 'nowrap' },
        }}
      >
        <Box sx={{ flex: '1 1 170px', minWidth: 0 }}>
          <Typography variant="subtitle2" sx={{ fontWeight: 900 }}>{film.name}</Typography>
          <Typography variant="caption" color="text.secondary">{film.caption}</Typography>
        </Box>
        <Stack direction="row" spacing={0.25} sx={{ alignItems: 'center', flexShrink: 0 }}>
          <Tooltip title="Previous film">
            <IconButton aria-label="Previous film" onClick={() => selectFilm(previousIndex)}><ChevronLeftIcon /></IconButton>
          </Tooltip>
          <Typography variant="caption" sx={{ minWidth: 32, textAlign: 'center', fontVariantNumeric: 'tabular-nums' }}>
            {index + 1} / {films.length}
          </Typography>
          <Tooltip title="Next film">
            <IconButton aria-label="Next film" onClick={() => selectFilm(nextIndex)}><ChevronRightIcon /></IconButton>
          </Tooltip>
          <Tooltip title={playLabel}>
            <IconButton
              aria-label={playLabel}
              onClick={() => setPlayPreference(!playing)}
              sx={{ transition: reducedMotion ? 'none' : undefined }}
            >
              {playing ? <PauseIcon /> : <PlayArrowIcon />}
            </IconButton>
          </Tooltip>
        </Stack>
      </Stack>
    </Box>
  )
}
