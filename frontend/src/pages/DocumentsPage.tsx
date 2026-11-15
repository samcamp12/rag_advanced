import { DocumentLibrary } from '../components/DocumentLibrary'
import { UploadForm } from '../components/UploadForm'

export function DocumentsPage() {
  return (
    <section>
      <h1>Documents</h1>
      <p className="muted">
        Markdown files are parsed, split into 600-token chunks (100 overlap), embedded server-side and indexed. PDF
        upload is planned for a later step. Markdown has no page numbers, so chunks record section headings instead.
      </p>
      <UploadForm />
      <h2>Library</h2>
      <DocumentLibrary />
    </section>
  )
}
