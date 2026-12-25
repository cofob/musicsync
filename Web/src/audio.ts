import type { Samples } from './renderer.ts'

/// The last samples of a node of the Web Audio API, for both sides.
export class AudioInput {
  private readonly left: Float32Array<ArrayBuffer>
  private readonly right: Float32Array<ArrayBuffer>
  private input: GainNode | null = null
  private sides: AnalyserNode[] = []
  private readonly nodes = new Set<AudioNode>()

  constructor(frames: number) {
    this.left = new Float32Array(frames)
    this.right = new Float32Array(frames)
  }

  connect(node: AudioNode): void {
    if (this.input && this.input.context !== node.context) this.disconnect()
    if (!this.input) {
      const { context } = node
      // A sound with one channel goes to both sides.
      this.input = new GainNode(context, { channelCount: 2, channelCountMode: 'explicit', channelInterpretation: 'speakers' })
      const splitter = new ChannelSplitterNode(context, { numberOfOutputs: 2 })
      this.input.connect(splitter)
      this.sides = [0, 1].map(side => {
        const analyser = new AnalyserNode(context, { fftSize: this.left.length, smoothingTimeConstant: 0 })
        splitter.connect(analyser, side)
        return analyser
      })
    }
    node.connect(this.input)
    this.nodes.add(node)
  }

  /// Without a node: all of them.
  disconnect(node?: AudioNode): void {
    for (const known of node ? [node] : [...this.nodes]) {
      if (this.nodes.delete(known)) known.disconnect(this.input!)
    }
    if (this.nodes.size === 0) {
      this.input?.disconnect()
      this.input = null
      this.sides = []
      this.left.fill(0)
      this.right.fill(0)
    }
  }

  read(): Samples {
    this.sides[0]?.getFloatTimeDomainData(this.left)
    this.sides[1]?.getFloatTimeDomainData(this.right)
    return { left: this.left, right: this.right, ...(this.input ? { rate: this.input.context.sampleRate } : {}) }
  }
}
