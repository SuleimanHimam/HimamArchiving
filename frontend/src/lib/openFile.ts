/** What a browser shows by itself and cannot carry script. Anything else is saved, never opened on our own address. */
const VIEWABLE = new Set(['application/pdf', 'image/png', 'image/jpeg', 'image/gif', 'image/webp'])

/** Shows a fetched file in a new tab when the browser can, otherwise downloads it under its own name. */
export function openFile(file: Blob, fileName: string) {
  const type = file.type.split(';')[0].trim().toLowerCase()
  const url = URL.createObjectURL(VIEWABLE.has(type) ? file : new Blob([file], { type: 'application/octet-stream' }))
  const a = document.createElement('a')
  a.href = url
  if (VIEWABLE.has(type)) { a.target = '_blank'; a.rel = 'noopener' }
  else a.download = fileName
  document.body.append(a)
  a.click()
  a.remove()
  // The new tab reads it as it loads.
  setTimeout(() => URL.revokeObjectURL(url), 60_000)
}
