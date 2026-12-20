const recording = document.querySelector("[data-recording-video]");
const message = document.querySelector("[data-recording-error]");
if (recording && message) {
    const showError = () => { message.hidden = false; };
    recording.addEventListener("error", showError);
    if (recording.error) showError();
}
