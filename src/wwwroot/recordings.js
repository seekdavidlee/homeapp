const recording = document.querySelector("[data-recording-video]");
const message = document.querySelector("[data-recording-error]");
if (recording && message) {
    const showError = () => { message.hidden = false; };
    recording.addEventListener("error", showError);
    if (recording.error) showError();
}

for (const image of document.querySelectorAll(".recording-tile img")) {
    const showPlaceholder = () => {
        const placeholder = document.createElement("span");
        placeholder.className = "recording-placeholder";
        placeholder.textContent = "No still available";
        image.replaceWith(placeholder);
    };
    image.addEventListener("error", showPlaceholder, { once: true });
    if (image.complete && !image.naturalWidth) showPlaceholder();
}
