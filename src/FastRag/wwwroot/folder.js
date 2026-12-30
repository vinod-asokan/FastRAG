// Browsers list every file in a chosen folder, so this passes on only the PDFs, including those in subfolders.
document.addEventListener('change', event => {
    const target = document.getElementById(event.target.dataset?.pdfFolder);
    if (!target) return;

    const pdfs = new DataTransfer();
    for (const file of event.target.files)
        if (file.name.toLowerCase().endsWith('.pdf')) pdfs.items.add(file);

    const chosen = event.target.files.length;
    // Clearing the choice lets the same folder be chosen again later.
    event.target.value = '';
    if (pdfs.files.length === 0) {
        if (chosen > 0) event.target.setCustomValidity('There are no PDFs in this folder.');
        event.target.reportValidity();
        event.target.setCustomValidity('');
        return;
    }
    target.files = pdfs.files;
    target.dispatchEvent(new Event('change', { bubbles: true }));
});
