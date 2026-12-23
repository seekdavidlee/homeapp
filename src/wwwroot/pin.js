const keypad = document.querySelector(".pin-keypad");
const pin = document.querySelector("#pin");

keypad.hidden = false;
keypad.addEventListener("click", event => {
    const digit = event.target.dataset.pinDigit;
    if (digit !== undefined && pin.value.length < pin.maxLength) pin.value += digit;
    else if (event.target.hasAttribute("data-pin-delete")) pin.value = pin.value.slice(0, -1);
});
