import { useEffect, useRef } from 'react';
import type { MediaRef } from './session';

export function VideoView({
  media,
  mirrored = false,
  label,
}: {
  media: MediaRef;
  mirrored?: boolean;
  label: string;
}) {
  const ref = useRef<HTMLVideoElement>(null);
  useEffect(() => {
    const element = ref.current;
    return element ? media.attach(element) : undefined;
  }, [media]);
  return (
    <video
      ref={ref}
      className={mirrored ? 'video mirrored' : 'video'}
      autoPlay
      playsInline
      muted
      aria-label={label}
    />
  );
}

export function AudioSink({ media, muted = false }: { media: MediaRef; muted?: boolean }) {
  const ref = useRef<HTMLAudioElement>(null);
  useEffect(() => {
    const element = ref.current;
    return element ? media.attach(element) : undefined;
  }, [media]);
  return <audio ref={ref} autoPlay muted={muted} />;
}
