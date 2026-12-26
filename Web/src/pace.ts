/// A clock for pictures that a display shows at an even rate. The times that browsers give are not even: Firefox rounds them to 1 ms,
/// and to 16.7 ms when it resists fingerprinting, so two pictures can have the same time. Effects would jerk with them.
export class SteadyClock {
  private last: { measured: number; given: number } | null = null
  private steps: number[] = []

  /// The time of this picture in seconds, from the measured one.
  tick(measured: number): number {
    const { last, steps } = this
    if (!last || Math.abs(measured - last.given) > 0.1) {
      this.steps = []
      this.last = { measured, given: measured }
      return measured
    }
    steps.push(measured - last.measured)
    if (steps.length > 60) steps.shift()
    // Without the longest and the shortest steps, because one late picture does not change the rate of the display.
    const cut = Math.floor(steps.length / 10), usual = [...steps].sort((a, b) => a - b).slice(cut, steps.length - cut)
    const next = last.given + usual.reduce((sum, step) => sum + step, 0) / usual.length
    const given = Math.max(last.given + 1e-4, next + (measured - next) / 20)
    this.last = { measured, given }
    return given
  }
}
