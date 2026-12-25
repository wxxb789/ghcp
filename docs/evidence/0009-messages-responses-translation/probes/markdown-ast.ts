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

export function section(root: MarkdownNode, name: string): MarkdownNode[] {
  const children = root.children ?? []
  const index = children.findIndex(node => node.type === 'heading' && text(node) === name)
  if (index < 0) throw new Error(`Missing Markdown heading ${name}`)
  const depth = children[index].depth ?? 0
  const next = children.findIndex((node, at) => at > index && node.type === 'heading' && (node.depth ?? 0) <= depth)
  return children.slice(index + 1, next < 0 ? undefined : next)
}

export function* tables(node: MarkdownNode): Generator<MarkdownNode> {
  if (node.type === 'table') yield node
  else for (const child of node.children ?? []) yield* tables(child)
}

// The contract uses semicolons in ordinary prose to delimit actions. A semicolon inside an inline-code node is data, not a delimiter.
export function actionEntries(cell: MarkdownNode): string[] {
  const entries: string[] = []
  let current = ''
  function visit(node: MarkdownNode) {
    if (node.type === 'text') {
      for (const rune of text(node)) {
        if (rune === ';') {
          entries.push(current.trim())
          current = ''
        } else current += rune
      }
    } else if (node.children) {
      for (const child of node.children) visit(child)
    } else current += text(node)
  }
  visit(cell)
  entries.push(current.trim())
  if (entries.some(entry => entry === '')) throw new Error('Empty test-quality action entry')
  return entries
}
