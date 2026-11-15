interface Props {
  title: string
  milestone: string
  description: string
}

export function NotImplemented({ title, milestone, description }: Props) {
  return (
    <section>
      <h1>{title}</h1>
      <p>{description}</p>
      <p className="muted">Not implemented yet — planned for {milestone}.</p>
    </section>
  )
}
