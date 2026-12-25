import type { ReactNode } from 'react';
import type { FileEntry } from './types';

type Kind = 'image' | 'archive' | 'code' | 'document' | 'sheet' | 'media' | 'program' | 'text';

const EXTENSIONS: Record<Kind, string> = {
  image: 'png jpg jpeg gif svg webp bmp ico tif tiff heic avif',
  archive: 'zip gz tgz tar bz2 xz 7z rar zst deb rpm iso img',
  code: 'html htm css scss js jsx ts tsx json xml yml yaml toml php py rb go rs java c h cpp cs sql vue lua conf ini env service',
  document: 'pdf doc docx odt rtf ppt pptx odp epub',
  sheet: 'xls xlsx ods csv tsv',
  media: 'mp3 wav flac ogg m4a mp4 mkv mov avi webm',
  program: 'sh bash zsh bat cmd ps1 exe msi appimage dmg pkg run',
  text: 'txt md log',
};
const KIND = new Map(Object.entries(EXTENSIONS).flatMap(([kind, list]) => list.split(' ').map((e) => [e, kind as Kind] as const)));

const MARKS: Record<Kind, ReactNode> = {
  image: <path d="m7.5 17 3-3.6 2 2.2 1.4-1.5 2.6 2.9M14.6 11.4h.01" />,
  archive: <path d="M11 5v1.5M12.5 7.5V9M11 10v1.5M12.5 12.5V14M10.7 15.5h2.2v2h-2.2z" />,
  code: <path d="m10 11.5-2.2 2.4L10 16.3M14 11.5l2.2 2.4-2.2 2.4" />,
  document: <path d="M8.5 11.5h7M8.5 14h7M8.5 16.5h4" />,
  sheet: <path d="M8 11.5h8v5.5H8zM12 11.5V17M8 14.2h8" />,
  media: <path d="m10.3 11.3 4.6 2.8-4.6 2.8z" />,
  program: <path d="m8.5 12 2 1.9-2 1.9M12.5 16.3h3" />,
  text: <path d="M8.5 11.5h7M8.5 14h7M8.5 16.5h7" />,
};

/** Folder or file, coloured by the kind of file. */
export function FileIcon({ entry, size = 20 }: { entry: Pick<FileEntry, 'name' | 'isDir'>; size?: number }) {
  const kind = KIND.get(entry.name.split('.').pop()!.toLowerCase());
  return (
    <svg className={`f-ico is-${entry.isDir ? 'folder' : (kind ?? 'plain')}`} width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={1.4} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      {entry.isDir ? (
        <>
          <path className="back" d="M3 7a2 2 0 0 1 2-2h4.2l2 2.2H19a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7Z" />
          <path className="front" d="M3 10.6a1.6 1.6 0 0 1 1.6-1.6h14.8a1.6 1.6 0 0 1 1.6 1.6V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-6.4Z" />
        </>
      ) : (
        <>
          <path className="page" d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8l-5-5Z" />
          <path d="M14 3v5h5" />
          {kind && MARKS[kind]}
        </>
      )}
    </svg>
  );
}
