(()=>{
 const room=document.querySelector('#assigned-dept'),person=document.querySelector('#assigned-person');
 function filterPeople(){
  for(const option of person.querySelectorAll('[data-room]')){
   option.hidden=option.disabled=option.dataset.room!=='0'&&option.dataset.room!==room.value;
  }
  if(person.selectedOptions[0]?.disabled)person.value='';
 }
 room.addEventListener('change',filterPeople);
 filterPeople();
})();
