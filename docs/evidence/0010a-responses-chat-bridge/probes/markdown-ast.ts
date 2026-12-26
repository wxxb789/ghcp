export interface MarkdownNode {
  type: string
  value?: string
  depth?: number
  children?: MarkdownNode[]
}

export function text(node: MarkdownNode): string {
  return node.value ?? (node.children ?? []).map(text).join('')
}

export function rows(table: MarkdownNode): string[][] {
  if (table.type !== 'table') throw new Error('Expected a Markdown table')
  return (table.children ?? []).map(row => (row.children ?? []).map(text))
}

export function section(root: MarkdownNode, depth: number, name: string): MarkdownNode[] {
  const children = root.children ?? []
  const index = children.findIndex(node => node.type === 'heading' && node.depth === depth && text(node) === name)
  if (index < 0) throw new Error(`Missing Markdown heading ${name}`)
  const next = children.findIndex((node, at) => at > index && node.type === 'heading' && (node.depth ?? 0) <= depth)
  return children.slice(index + 1, next < 0 ? undefined : next)
}

export function* tables(node: MarkdownNode): Generator<MarkdownNode> {
  if (node.type === 'table') yield node
  else for (const child of node.children ?? []) yield* tables(child)
}
