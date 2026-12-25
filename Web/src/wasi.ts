// The few functions of WASI that the standard libraries of Swift and C++ want. The module has no files and no arguments.
const missing = 8 // EBADF

export function wasi(memory: () => WebAssembly.Memory): Record<string, (...values: never[]) => number> {
  const decoder = new TextDecoder()
  let line = ''
  const view = (): DataView => new DataView(memory().buffer)
  const none = (count: number, size: number): number => {
    view().setUint32(count, 0, true)
    view().setUint32(size, 0, true)
    return 0
  }
  return {
    args_get: () => 0,
    args_sizes_get: none,
    environ_get: () => 0,
    environ_sizes_get: none,
    clock_time_get: (_clock: number, _precision: bigint, out: number) => {
      view().setBigUint64(out, BigInt(Math.round(performance.now() * 1e6)), true)
      return 0
    },
    random_get: (at: number, size: number) => {
      for (let done = 0; done < size; done += 65536)
        crypto.getRandomValues(new Uint8Array(memory().buffer as ArrayBuffer, at + done, Math.min(65536, size - done)))
      return 0
    },
    // Messages of the standard libraries, before the module stops.
    fd_write: (file: number, list: number, count: number, out: number) => {
      if (file !== 1 && file !== 2) return missing
      let size = 0
      for (let i = 0; i < count; ++i) {
        const length = view().getUint32(list + 8 * i + 4, true)
        line += decoder.decode(new Uint8Array(memory().buffer, view().getUint32(list + 8 * i, true), length).slice())
        size += length
      }
      const lines = line.split('\n')
      line = lines.pop()!
      for (const text of lines) console.error(text)
      view().setUint32(out, size, true)
      return 0
    },
    fd_read: () => missing,
    fd_close: () => missing,
    fd_seek: () => missing,
    fd_fdstat_get: () => missing,
    fd_fdstat_set_flags: () => missing,
    fd_prestat_get: () => missing,
    fd_prestat_dir_name: () => missing,
    path_open: () => missing,
    poll_oneoff: () => missing,
    proc_exit: (code: number) => { throw new Error(`The renderer stopped (${code})`) },
  }
}
