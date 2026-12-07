/** Printing a PDF the server made, and reading the error when it made none. */

/** Opens the browser's print dialog on the PDF, in a hidden frame; in a new tab where a frame cannot print. */
export function printPdf(pdf: Blob) {
  const url = URL.createObjectURL(new Blob([pdf], { type: 'application/pdf' }))
  const frame = document.createElement('iframe')
  frame.title = 'print'
  frame.style.cssText = 'position:fixed;inset-inline-end:0;inset-block-end:0;width:0;height:0;border:0'
  frame.onload = () => {
    try {
      frame.contentWindow!.focus()
      frame.contentWindow!.print()
    } catch {
      window.open(url, '_blank', 'noopener')
    }
  }
  frame.src = url
  document.body.append(frame)
  // The dialog reads the frame for as long as it is open, and closing it fires nothing here.
  setTimeout(() => { frame.remove(); URL.revokeObjectURL(url) }, 10 * 60_000)
}

/** The server's own message when a file was asked for: the error body then arrives as a blob too. */
export async function blobError(err: unknown, fallback: string): Promise<string> {
  const body = (err as { response?: { data?: unknown } })?.response?.data
  if (!(body instanceof Blob)) return fallback
  try { return (JSON.parse(await body.text()) as { error?: string }).error ?? fallback }
  catch { return fallback }
}
